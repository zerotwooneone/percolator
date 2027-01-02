// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// OS shell launcher realization. Prefers the platform <c>ILauncher</c> service and
/// falls back to a shell-executed process start.
/// </summary>
public sealed class LauncherService : ILauncherService
{
    /// <inheritdoc />
    public async Task<bool> OpenDirectoryAsync(string path, CancellationToken ct = default)
    {
        if (!IsLaunchableDirectoryPath(path))
        {
            return false;
        }

        try
        {
            var mainWindow = await Dispatcher.UIThread.InvokeAsync(() =>
                (Avalonia.Application.Current?.ApplicationLifetime
                    as IClassicDesktopStyleApplicationLifetime)?.MainWindow);

            if (mainWindow is TopLevel topLevel)
            {
                var dir = new DirectoryInfo(path);
                if (await topLevel.Launcher.LaunchDirectoryInfoAsync(dir))
                {
                    return true;
                }
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open directory '{path}': {ex}");
            return false;
        }
    }

    /// <inheritdoc />
    public Task<bool> RevealInFileManagerAsync(RootDirectoryPath directory, CancellationToken ct = default)
    {
        var path = directory.Value;
        if (!IsLaunchableRevealPath(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            return Task.FromResult(false);
        }

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Process.Start(BuildRevealStartInfo(path));
            }
            else
            {
                var folder = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }

            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to reveal '{path}' in file manager: {ex}");
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Builds the Windows <c>explorer.exe /select,&lt;path&gt;</c> start info. The path rides in
    /// the same argument as the switch — a separate <c>/select,</c> argument and comma-containing
    /// paths both misparse. Test seam for the arg-shape assertion.
    /// </summary>
    internal static ProcessStartInfo BuildRevealStartInfo(string path)
    {
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add($"/select,{path}");
        return psi;
    }

    /// <summary>
    /// Directories only ever reach the shell — a fully-qualified path that exists on disk.
    /// UNC/device prefixes are rejected (they would open an outbound SMB/NTLM connection).
    /// </summary>
    private static bool IsLaunchableDirectoryPath(string path) =>
        !string.IsNullOrEmpty(path)
        && Path.IsPathFullyQualified(path)
        && !path.StartsWith("\\\\")
        && !path.StartsWith("//")
        && Directory.Exists(path);

    /// <summary>Reveal accepts files or directories but applies the same quoting/UNC guards.</summary>
    private static bool IsLaunchableRevealPath(string path) =>
        !string.IsNullOrEmpty(path)
        && path.IndexOf('"') < 0
        && path.All(c => !char.IsControl(c))
        && Path.IsPathFullyQualified(path)
        && !path.StartsWith("\\\\")
        && !path.StartsWith("//");
}
