using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Infrastructure.Persistence;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Topology;

namespace Percolator.Simulator.Tests.Architecture;

/// <summary>
/// IL/reflection guardrails preventing cross-host RAM peeking, service-provider backdoors,
/// and transport/ingress bypass seams from being reintroduced into the simulator.
/// </summary>
[TestFixture]
public sealed class SimulatorArchitectureBoundaryTests
{
    private static readonly Assembly SimAssembly = typeof(ISimulatedPersonaHost).Assembly;

    private static IEnumerable<Type> SimulatorTypes =>
        SimAssembly.GetTypes().Where(t => t.Namespace?.StartsWith("Percolator.Simulator", StringComparison.Ordinal) == true);

    [Test]
    public void PersonaAndRelayTypes_NeverHoldCrossHostReferences()
    {
        var relayTypes = new[]
        {
            typeof(ISimulatedRelayHost), typeof(SimulatedRelayHost),
            typeof(IExchangeNodeFacade), typeof(ExchangeNodeFacade)
        };
        var personaTypes = new[]
        {
            typeof(ISimulatedPersonaHost), typeof(SimulatedPersonaHost),
            typeof(IPersonaNodeFacade), typeof(PersonaNodeFacade)
        };

        var violations = new List<string>();
        foreach (var type in SimulatorTypes)
        {
            // Compiler-generated closures/state machines inherit the identity of the outermost
            // declaring type (async hoisting leaks local variables as fields on d__ types).
            var classificationType = type;
            while (classificationType.IsNested && classificationType.DeclaringType != null)
            {
                classificationType = classificationType.DeclaringType;
            }

            // ViewModels are the UI composition layer — they legitimately reference facades of
            // multiple nodes. The guard targets simulated-host seams (hosts, facades, factories,
            // query services), not orchestration/UI types.
            if (classificationType.Name.EndsWith("ViewModel", StringComparison.Ordinal))
            {
                continue;
            }

            var isPersonaType = classificationType.Name.Contains("Persona", StringComparison.Ordinal)
                || (classificationType.Namespace?.Contains("Persona", StringComparison.Ordinal) ?? false);
            var isRelayType = classificationType.Name.Contains("Relay", StringComparison.Ordinal)
                || classificationType.Name.Contains("Exchange", StringComparison.Ordinal)
                || (classificationType.Namespace?.Contains("RelayedChat", StringComparison.Ordinal) ?? false);

            // A type classified as both (e.g. "PersonaRelayBridge") must satisfy BOTH
            // directions — skip would hide real violations on exactly the risky seams.
            var forbidden = (isPersonaType, isRelayType) switch
            {
                (true, true) => relayTypes.Concat(personaTypes).ToArray(),
                (true, false) => relayTypes,
                (false, true) => personaTypes,
                _ => null
            };
            if (forbidden == null)
            {
                continue;
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (forbidden.Any(f => f.IsAssignableFrom(field.FieldType) || f == field.FieldType))
                {
                    violations.Add($"{type.FullName} field {field.Name} : {field.FieldType.Name}");
                }
            }
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (forbidden.Any(f => f.IsAssignableFrom(prop.PropertyType) || f == prop.PropertyType))
                {
                    violations.Add($"{type.FullName} property {prop.Name} : {prop.PropertyType.Name}");
                }
            }
            foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var p in ctor.GetParameters())
                {
                    if (forbidden.Any(f => f.IsAssignableFrom(p.ParameterType) || f == p.ParameterType))
                    {
                        violations.Add($"{type.FullName} ctor param {p.Name} : {p.ParameterType.Name}");
                    }
                }
            }
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (forbidden.Any(f => f.IsAssignableFrom(method.ReturnType) || f == method.ReturnType))
                {
                    violations.Add($"{type.FullName}.{method.Name} returns {method.ReturnType.Name}");
                }
                foreach (var p in method.GetParameters())
                {
                    if (forbidden.Any(f => f.IsAssignableFrom(p.ParameterType) || f == p.ParameterType))
                    {
                        violations.Add($"{type.FullName}.{method.Name} param {p.Name} : {p.ParameterType.Name}");
                    }
                }

                // IL-level: calling a method declared on a forbidden type, or resolving one
                // through a generic call (e.g. GetRequiredService<ISimulatedRelayHost>),
                // is a peek even when no field/property/signature references it.
                foreach (var called in GetCalledMethods(method))
                {
                    if (called.DeclaringType != null &&
                        forbidden.Any(f => f.IsAssignableFrom(called.DeclaringType) || f == called.DeclaringType))
                    {
                        violations.Add($"{type.FullName}.{method.Name} calls {called.DeclaringType?.Name}.{called.Name}");
                    }
                    if (called is MethodInfo { IsGenericMethod: true } genericCall &&
                        genericCall.GetGenericArguments().Any(g => forbidden.Any(f => f.IsAssignableFrom(g) || f == g)))
                    {
                        violations.Add($"{type.FullName}.{method.Name} generic call {called.Name}<{string.Join(",", genericCall.GetGenericArguments().Select(g => g.Name))}>");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "persona and relay/exchange types are separate simulated hosts and must never hold references to each other");
    }

    [Test]
    public void SimulatorInterfaces_NeverExposeServiceProviderOrScopeFactory()
    {
        var violations = new List<string>();
        foreach (var type in SimulatorTypes.Where(t => t.IsInterface))
        {
            foreach (var prop in type.GetProperties())
            {
                if (prop.PropertyType == typeof(IServiceProvider) || prop.PropertyType == typeof(IServiceScopeFactory))
                {
                    violations.Add($"{type.FullName}.{prop.Name} : {prop.PropertyType.Name}");
                }
            }
            foreach (var method in type.GetMethods())
            {
                if (method.ReturnType == typeof(IServiceProvider) || method.ReturnType == typeof(IServiceScopeFactory))
                {
                    violations.Add($"{type.FullName}.{method.Name} returns {method.ReturnType.Name}");
                }
            }
        }

        violations.Should().BeEmpty(
            "simulator interfaces must not expose IServiceProvider/IServiceScopeFactory; use gated driving-port access instead");
    }

    [Test]
    public void PercolatorDbContext_IsRestrictedToRelayInspectorAndHostBootstrap()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(SimulatedRelayHost),
            "SimulatorRelayDbContextFactory",
            "SimulatorRelayQueryService",
            "SimulatorNotifyingRelayCapabilityStoreDecorator"
        };

        var violations = new List<string>();
        foreach (var type in SimulatorTypes)
        {
            // Compiler-generated nested types (async state machines, closures) inherit the
            // allowlist status of the outermost declaring type.
            var outermost = type;
            while (outermost.IsNested && outermost.DeclaringType != null)
            {
                outermost = outermost.DeclaringType;
            }

            if (allowed.Contains(outermost.Name))
            {
                continue;
            }

            var referencesDbContext =
                type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Any(f => f.FieldType == typeof(PercolatorDbContext))
                || type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Any(p => p.PropertyType == typeof(PercolatorDbContext))
                || type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .SelectMany(c => c.GetParameters())
                    .Any(p => p.ParameterType == typeof(PercolatorDbContext))
                || type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Any(m => GetCalledMethods(m).Any(c => c.DeclaringType == typeof(PercolatorDbContext)));

            if (referencesDbContext)
            {
                violations.Add(type.FullName ?? type.Name);
            }
        }

        violations.Should().BeEmpty(
            "PercolatorDbContext is an infrastructure detail restricted to the relay inspector and host bootstrap; persona code must use query services");
    }

    [Test]
    public void SimulatorTypes_NeverCallTransportOrIngressBypassSeams()
    {
        var bannedCallTargets = new[]
        {
            typeof(IInboundIngressPipeline),
            typeof(ISealedEnvelopeUnwrapper)
        };

        var violations = new List<string>();
        foreach (var type in SimulatorTypes)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                foreach (var called in GetCalledMethods(method))
                {
                    if (bannedCallTargets.Any(b => b.IsAssignableFrom(called.DeclaringType)))
                    {
                        violations.Add($"{type.FullName}.{method.Name} -> {called.DeclaringType?.Name}.{called.Name}");
                    }
                    else if (called.Name == "Rehydrate")
                    {
                        violations.Add($"{type.FullName}.{method.Name} -> {called.DeclaringType?.Name}.Rehydrate");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "simulator types must not call the ingress pipeline, sealed-envelope unwrapper, or persistence Rehydrate methods directly");
    }

    [Test]
    public void PresetAndScenarioRunners_NeverCallTaskDelay()
    {
        var runnerTypes = new[]
        {
            "Percolator.Simulator.Features.Scenarios.Presets.SimulatorPresetRunner",
            "Percolator.Simulator.Features.Scenarios.ScenarioRunnerService",
            "Percolator.Simulator.Features.Scenarios.NodeConvergenceWaiter"
        };

        var violations = new List<string>();
        foreach (var typeName in runnerTypes)
        {
            var type = SimAssembly.GetType(typeName);
            Assert.That(type, Is.Not.Null, $"expected type '{typeName}' in {SimAssembly.GetName().Name}");

            // Include compiler-generated nested types: async methods compile their bodies
            // into MoveNext() on a <MethodName>d__N state machine, which is where Task.Delay
            // call sites actually live.
            // Compiler-generated nested types nest arbitrarily deep (closures inside
            // async state machines, local-function display classes): recurse.
            var typesToScan = new List<Type>();
            var pending = new Stack<Type>();
            pending.Push(type!);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                typesToScan.Add(current);
                foreach (var nested in current.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                {
                    pending.Push(nested);
                }
            }

            foreach (var scanType in typesToScan)
            {
                foreach (var method in scanType.GetMethods(
                             BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                             BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    foreach (var called in GetCalledMethods(method))
                    {
                        if ((called.DeclaringType == typeof(Task) && called.Name == nameof(Task.Delay)) ||
                            (called.DeclaringType == typeof(Thread) && called.Name == nameof(Thread.Sleep)) ||
                            called.DeclaringType == typeof(PeriodicTimer))
                        {
                            violations.Add($"{scanType.FullName}.{method.Name} -> {called.DeclaringType?.Name}.{called.Name}");
                        }
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "preset/scenario runners must use NodeConvergenceWaiter event-driven waits; Task.Delay synchronization sleeps are banned");
    }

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

        if (body == null) yield break;

        var il = body.GetILAsByteArray();
        if (il == null) yield break;

        var module = method.Module;

        for (int i = 0; i < il.Length; i++)
        {
            byte op = il[i];
            // call is 0x28, callvirt is 0x6F, newobj is 0x73
            if (op == 0x28 || op == 0x6F || op == 0x73)
            {
                if (i + 4 < il.Length)
                {
                    int metadataToken = BitConverter.ToInt32(il, i + 1);
                    MethodBase? called = null;
                    try
                    {
                        called = module.ResolveMethod(metadataToken);
                    }
                    catch
                    {
                    }

                    if (called != null)
                    {
                        yield return called;
                    }

                    i += 4;
                }
            }
        }
    }
}
