// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-15] before modifying this file.

namespace Percolator.Desktop.Tests.Architecture;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop;

/// <summary>
/// IL/reflection boundary guardrails enforcing [VM-003], [VM-006], and [VM-010] ([DESK-15]):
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
}
