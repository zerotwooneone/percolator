// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-15] before modifying this file.

namespace Percolator.Desktop.Tests.Architecture;

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop;

/// <summary>
/// IL/reflection boundary guardrails enforcing [VM-003], [VM-006], [VM-010] ([DESK-15]) and
/// [VM-011] ([DESK-19]):
/// no UI State Service or ViewModel holds a domain/persistence store or repository reference,
/// no ViewModel carries a service-provider backdoor or nullable-optional ctor dep, and no
/// Desktop test synchronizes on Task.Delay/Thread.Sleep (event-driven convergence only).
/// </summary>
[TestFixture]
public sealed class DesktopArchitectureBoundaryTests
{
    private static readonly Assembly DesktopAssembly = typeof(App).Assembly;
    private static readonly Assembly TestsAssembly = typeof(DesktopArchitectureBoundaryTests).Assembly;

    /// <summary>Namespaces whose <c>*Repository</c>/<c>*Store</c> types must never appear on scanned Desktop types.</summary>
    private static readonly string[] ForbiddenStoreNamespaces =
    {
        "Percolator.Domain.",
        "Percolator.Application.Ports",
        "Percolator.Apps.",
        "Percolator.Infrastructure.Persistence",
    };

    /// <summary>Screen-2 pre-shell bootstrap facades exempt from the scan per the DESK-15 spec.</summary>
    private static readonly HashSet<string> ExemptTypes = new(StringComparer.Ordinal)
    {
        "Percolator.Desktop.Common.Services.PersonaDirectoryService",
        "Percolator.Desktop.Common.Services.ExchangeDirectoryService",
    };

    /// <summary>Desktop-owned presentation settings surface explicitly allowed by the spec.</summary>
    private static readonly Type AllowedSettingsType =
        typeof(Percolator.Desktop.Common.Storage.IDesktopSettingsRepository);

    private static IEnumerable<Type> AllTypes(Assembly assembly) =>
        assembly.GetTypes().SelectMany(t => SelfAndNested(t));

    private static IEnumerable<Type> SelfAndNested(Type type)
    {
        yield return type;
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            foreach (var inner in SelfAndNested(nested))
            {
                yield return inner;
            }
        }
    }

    [Test]
    public void ViewModelsAndUiStateServices_NeverInjectDomainOrPersistenceRepositories()
    {
        var scanned = DesktopAssembly.GetTypes()
            .Where(t =>
                t.Namespace?.StartsWith("Percolator.Desktop.Features.", StringComparison.Ordinal) == true ||
                t.Namespace?.StartsWith("Percolator.Desktop.Common.Services", StringComparison.Ordinal) == true)
            .Where(t => t.FullName is not null && !ExemptTypes.Contains(t.FullName))
            // Compiler-generated state machines/display classes hoist method *locals* to
            // fields — a per-call scoped `GetRequiredService<T>` inside a method is the
            // sanctioned pattern ([VM-003]), not a held reference. Scan authored types only.
            .Where(t => !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))
            .ToList();

        var violations = new List<string>();
        foreach (var type in scanned)
        {
            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (IsForbiddenStoreOrRepository(field.FieldType))
                {
                    violations.Add($"{type.FullName} field {field.Name} : {field.FieldType.Name}");
                }
            }

            foreach (var prop in type.GetProperties(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (IsForbiddenStoreOrRepository(prop.PropertyType))
                {
                    violations.Add($"{type.FullName} property {prop.Name} : {prop.PropertyType.Name}");
                }
            }

            foreach (var ctor in type.GetConstructors(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var p in ctor.GetParameters())
                {
                    if (IsForbiddenStoreOrRepository(p.ParameterType))
                    {
                        violations.Add($"{type.FullName} ctor param {p.Name} : {p.ParameterType.Name}");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "UI State Services and ViewModels must not hold domain/persistence *Repository/*Store references — " +
            "resolve scoped ports per call inside a service facade ([VM-003])");
    }

    [Test]
    public void ViewModels_NeverInjectServiceProviderOrNullableOptionalServices()
    {
        var viewModels = DesktopAssembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("Percolator.Desktop", StringComparison.Ordinal) == true)
            .Where(t => t.Name.EndsWith("ViewModel", StringComparison.Ordinal))
            .ToList();

        var violations = new List<string>();
        foreach (var type in viewModels)
        {
            foreach (var ctor in type.GetConstructors(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var p in ctor.GetParameters())
                {
                    if (p.ParameterType == typeof(IServiceProvider) ||
                        p.ParameterType == typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory))
                    {
                        violations.Add($"{type.FullName} ctor param {p.Name} : {p.ParameterType.Name} (service locator)");
                    }

                    if (p.HasDefaultValue && p.ParameterType.IsInterface)
                    {
                        violations.Add($"{type.FullName} ctor param {p.Name} : {p.ParameterType.Name} (nullable-optional interface)");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "ViewModels must declare every dependency as a non-optional ctor param — " +
            "no IServiceProvider/IServiceScopeFactory service-locator backdoors, no optional interface deps ([VM-003])");
    }

    [Test]
    public void DesktopTests_NeverCallTaskDelay()
    {
        var violations = new List<string>();
        foreach (var type in AllTypes(TestsAssembly))
        {
            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                foreach (var called in GetCalledMethods(method))
                {
                    if ((called.DeclaringType == typeof(Task) && called.Name == nameof(Task.Delay)) ||
                        (called.DeclaringType == typeof(Thread) && called.Name == nameof(Thread.Sleep)))
                    {
                        violations.Add(
                            $"{type.FullName}.{method.Name} -> {called.DeclaringType?.Name}.{called.Name}");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "Desktop tests must converge on event-driven R3/TaskCompletionSource signals — " +
            "Task.Delay and Thread.Sleep timing sleeps are banned ([VM-010])");
    }

    /// <summary>
    /// True when <paramref name="type"/> is, or implements, a <c>*Repository</c>/<c>*Store</c>
    /// interface declared in a forbidden namespace. <see cref="AllowedSettingsType"/> is the
    /// Desktop-owned settings surface the spec explicitly permits.
    /// </summary>
    private static bool IsForbiddenStoreOrRepository(Type type)
    {
        foreach (var candidate in new[] { type }.Concat(type.GetInterfaces()))
        {
            if (candidate == AllowedSettingsType)
            {
                continue;
            }

            var name = candidate.Name;
            var ns = candidate.Namespace ?? string.Empty;
            if ((name.EndsWith("Repository", StringComparison.Ordinal) ||
                 name.EndsWith("Store", StringComparison.Ordinal)) &&
                ForbiddenStoreNamespaces.Any(f => ns.StartsWith(f, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Minimal IL call-site extractor — yields every method resolved from
    /// <c>call</c>/<c>callvirt</c>/<c>newobj</c> tokens (0x28/0x6F/0x73). Async bodies live on
    /// the compiler-generated <c>&lt;*&gt;d__*</c> state machines, which
    /// <see cref="AllTypes"/> surfaces as nested types.
    /// </summary>
    private static IEnumerable<MethodBase> GetCalledMethods(MethodBase method)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch
        {
            yield break;
        }

        if (body == null)
        {
            yield break;
        }

        var il = body.GetILAsByteArray();
        if (il == null)
        {
            yield break;
        }

        var module = method.Module;
        for (var i = 0; i < il.Length; i++)
        {
            var op = il[i];
            if (op != 0x28 && op != 0x6F && op != 0x73)
            {
                continue;
            }

            if (i + 4 >= il.Length)
            {
                continue;
            }

            var metadataToken = BitConverter.ToInt32(il, i + 1);
            MethodBase? called = null;
            try
            {
                called = module.ResolveMethod(metadataToken);
            }
            catch
            {
                // Token from a non-method operand or a generic context that cannot resolve — skip.
            }

            if (called != null)
            {
                yield return called;
            }

            i += 4;
        }
    }

    /// <summary>
    /// Element local-names that bound a XAML parent walk for the virtualization check —
    /// a template or popup subtree is measured against its own viewport, not the host's.
    /// </summary>
    private static readonly HashSet<string> XamlBoundaryElements = new(StringComparer.Ordinal)
    {
        "DataTemplate", "TreeDataTemplate", "ControlTemplate", "ItemsPanelTemplate",
        "Flyout", "MenuFlyout", "Popup", "ContextMenu",
    };
    // WrapPanel is flagged conservatively: Avalonia passes its own constraint to children, so
    // a bounded WrapPanel is safe — but a virtualized list inside one is suspicious enough to
    // force an explicit Height/MaxHeight. DockPanel/custom panels remain out of scope.

    private static readonly HashSet<string> VirtualizedListElements = new(StringComparer.Ordinal)
    {
        "ListBox", "ItemsRepeater", "DataGrid",
    };

    [Test]
    public void DesktopAssembly_NeverBlocksSynchronouslyOnTasksOrLocks()
    {
        var violations = new List<string>();
        foreach (var type in AllTypes(DesktopAssembly))
        {
            var isStateMachine = typeof(System.Runtime.CompilerServices.IAsyncStateMachine).IsAssignableFrom(type);
            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (type.Name == "Program" && method.Name == "Main")
                {
                    continue;
                }

                foreach (var called in GetCalledMethods(method))
                {
                    var decl = called.DeclaringType;
                    var name = called.Name;

                    var banned =
                        (decl == typeof(Task) &&
                         (name == nameof(Task.Wait) || name == nameof(Task.WaitAll) || name == nameof(Task.WaitAny))) ||
                        (decl is { IsGenericType: true } && name == "get_Result" &&
                         (decl.GetGenericTypeDefinition() == typeof(Task<>) ||
                          decl.GetGenericTypeDefinition() == typeof(ValueTask<>))) ||
                        (decl == typeof(Thread) && (name == nameof(Thread.Sleep) || name == nameof(Thread.Join))) ||
                        (decl == typeof(SemaphoreSlim) && name == "Wait") ||
                        (decl == typeof(ManualResetEventSlim) && name == "Wait") ||
                        (decl == typeof(CountdownEvent) && name == "Wait") ||
                        (decl == typeof(Barrier) && name == "SignalAndWait") ||
                        (decl == typeof(SpinWait) && name == "SpinUntil") ||
                        (decl == typeof(Monitor) && name == "Wait") ||
                        (decl == typeof(Avalonia.Threading.Dispatcher) && name == "Invoke") ||
                        (decl is not null && decl.FullName is not null &&
                         decl.FullName.StartsWith("Avalonia.Threading.DispatcherOperation", StringComparison.Ordinal) &&
                         name == "Wait") ||
                        (decl is not null && typeof(WaitHandle).IsAssignableFrom(decl) &&
                         (name == nameof(WaitHandle.WaitOne) || name == nameof(WaitHandle.WaitAll) ||
                          name == nameof(WaitHandle.WaitAny)));

                    // Deliberately NOT banned: Monitor.Enter / Monitor.TryEnter (the lock{} idiom is the
                    // sanctioned short-critical-section pattern across Desktop state services — ~15 files)
                    // and ReaderWriterLockSlim acquisition. Brief lock holds are not sync-over-async.

                    // Synchronous awaiter blocking is banned outside compiler-generated
                    // MoveNext continuations (which legitimately call GetResult on awaited ops).
                    if (!banned && !isStateMachine && name == "GetResult" &&
                        decl?.Namespace == "System.Runtime.CompilerServices" &&
                        decl.Name.Contains("Awaiter", StringComparison.Ordinal))
                    {
                        banned = true;
                    }

                    if (banned)
                    {
                        violations.Add($"{type.FullName}.{method.Name} -> {decl?.Name}.{name}");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "Percolator.Desktop must never block a thread on tasks or wait primitives — " +
            "sync-over-async (.Result/.Wait()/GetResult(), Thread.Sleep/Join, WaitHandle.*, " +
            "ManualResetEventSlim/CountdownEvent/Barrier waits, SpinWait.SpinUntil, Monitor.Wait, " +
            "synchronous Dispatcher.Invoke/DispatcherOperation.Wait) freezes or deadlocks the " +
            "Avalonia UI thread ([VM-011])");
    }

    [Test]
    public void DesktopAssembly_NeverReferencesEfCoreOrAdoTypes()
    {
        var violations = new List<string>();
        foreach (var type in AllTypes(DesktopAssembly))
        {
            if (type.BaseType is { } baseType && IsEfCoreOrAdoType(baseType))
            {
                violations.Add($"{type.FullName} base : {baseType.FullName}");
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (IsEfCoreOrAdoType(iface))
                {
                    violations.Add($"{type.FullName} interface : {iface.FullName}");
                }
            }

            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsEfCoreOrAdoType(field.FieldType))
                {
                    violations.Add($"{type.FullName} field {field.Name} : {field.FieldType.FullName}");
                }
            }

            foreach (var prop in type.GetProperties(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsEfCoreOrAdoType(prop.PropertyType))
                {
                    violations.Add($"{type.FullName} property {prop.Name} : {prop.PropertyType.FullName}");
                }
            }

            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsEfCoreOrAdoType(method.ReturnType))
                {
                    violations.Add($"{type.FullName}.{method.Name} returns : {method.ReturnType.FullName}");
                }

                foreach (var param in method.GetParameters())
                {
                    if (IsEfCoreOrAdoType(param.ParameterType))
                    {
                        violations.Add($"{type.FullName}.{method.Name} param {param.Name} : {param.ParameterType.FullName}");
                    }
                }

                MethodBody? body;
                try
                {
                    body = method.GetMethodBody();
                }
                catch
                {
                    body = null;
                }

                if (body is not null)
                {
                    foreach (var local in body.LocalVariables)
                    {
                        if (IsEfCoreOrAdoType(local.LocalType))
                        {
                            violations.Add($"{type.FullName}.{method.Name} local : {local.LocalType.FullName}");
                        }
                    }
                }

                foreach (var called in GetCalledMethods(method))
                {
                    if (called.DeclaringType is { } calledType && IsEfCoreOrAdoType(calledType))
                    {
                        violations.Add($"{type.FullName}.{method.Name} -> {calledType.FullName}.{called.Name}");
                    }
                }
            }
        }

        violations.Distinct().ToList().Should().BeEmpty(
            "Percolator.Desktop must not touch EF Core / ADO.NET (Microsoft.EntityFrameworkCore.*, " +
            "Microsoft.Data.Sqlite.*, System.Data.Common.*) — persistence belongs behind Application " +
            "ports resolved in session scopes ([VM-011])");
    }

    /// <summary>
    /// True when <paramref name="type"/> or any of its generic arguments is declared in an
    /// EF Core / ADO.NET namespace.
    /// </summary>
    private static bool IsEfCoreOrAdoType(Type type)
    {
        var ns = type.Namespace ?? string.Empty;
        if (ns.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) ||
            ns.StartsWith("System.Data.Common", StringComparison.Ordinal))
        {
            return true;
        }

        return type.GetGenericArguments().Any(IsEfCoreOrAdoType);
    }

    [Test]
    public void DesktopXamlViews_NeverNestVirtualizedListsInsideUnboundedContainers()
    {
        var repoRoot = FindRepoRoot();
        var viewsDir = Path.Combine(repoRoot, "Percolator.Desktop");
        Directory.Exists(viewsDir).Should().BeTrue(
            $"expected views directory under resolved repo root {repoRoot}");

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(viewsDir, "*.axaml", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(file);
            foreach (var element in doc.Descendants())
            {
                var localName = element.Name.LocalName;
                if (!VirtualizedListElements.Contains(localName))
                {
                    continue;
                }

                if (HasFiniteHeight(element))
                {
                    continue;
                }

                for (var ancestor = element.Parent;
                     ancestor is not null && !XamlBoundaryElements.Contains(ancestor.Name.LocalName);
                     ancestor = ancestor.Parent)
                {
                    var ancestorName = ancestor.Name.LocalName;
                    // ItemsRepeater has no built-in scroller: ScrollViewer is its designed
                    // scroll host — the attached layout virtualizes against the scroller's
                    // viewport, so the scroller terminates the ancestor walk. WrapPanel and
                    // unbounded StackPanel parents break its realization window and stay flagged.
                    if (ancestorName == "ScrollViewer" && localName == "ItemsRepeater")
                    {
                        break;
                    }
                    var isUnboundedStackPanel =
                        ancestorName == "StackPanel" &&
                        !string.Equals(
                            (string?)ancestor.Attribute("Orientation"), "Horizontal", StringComparison.Ordinal);
                    if (ancestorName == "ScrollViewer" || ancestorName == "WrapPanel" || isUnboundedStackPanel)
                    {
                        violations.Add($"{Path.GetFileName(file)}: <{localName}> inside <{ancestorName}>");
                        break;
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "virtualized list controls measured inside a ScrollViewer, WrapPanel, or vertical " +
            "StackPanel get infinite height and silently lose item virtualization — give the " +
            "list a finite viewport (a *-sized grid row or explicit Height/MaxHeight) ([VM-011])");
    }

    private static bool HasFiniteHeight(XElement element)
    {
        foreach (var attr in new[] { "Height", "MaxHeight" })
        {
            var raw = (string?)element.Attribute(attr);
            if (raw is not null && double.TryParse(raw, out var value) && !double.IsNaN(value) && !double.IsInfinity(value))
            {
                return true;
            }
        }

        return false;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Percolator.sln")))
        {
            dir = dir.Parent;
        }

        Assert.That(dir, Is.Not.Null,
            "could not locate Percolator.sln walking up from test output — repository layout changed");
        return dir!.FullName;
    }
}
