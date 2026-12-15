using System.Reflection;
using EnergyBillingEngine.Application.Billing;
using EnergyBillingEngine.Domain;
using EnergyBillingEngine.Infrastructure.SpotPrices;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Domain;

/// <summary>
/// Binary floating point cannot represent 0.1 exactly, so a single <see cref="double"/> in a price or quantity
/// can shift an invoice by a cent. This guards every signature of the code that calculates money and energy.
/// </summary>
/// <remarks>
/// Reflection sees fields, properties, parameters and return types, not local variables; a local double would
/// still have to cross one of these signatures to reach an invoice. The PDF renderer is excluded on purpose:
/// QuestPDF sizes are float, and it only prints amounts that were calculated before.
/// </remarks>
public sealed class DecimalOnlyTests
{
    private static readonly Type[] FloatingPoint = [typeof(double), typeof(float), typeof(Half)];

    private static readonly string[] Areas = ["Domain", "Application", "Infrastructure.SpotPrices"];

    public static TheoryData<string> CalculatingCode => new(Areas);

    [Theory]
    [MemberData(nameof(CalculatingCode))]
    public void Calculating_code_uses_no_binary_floating_point(string area)
    {
        var offenders = TypesOf(area)
            .SelectMany(type => SignatureTypes(type).Where(t => UsesFloatingPoint(t.Type)).Select(t => $"{type.FullName}.{t.Member}"))
            .Distinct()
            .ToList();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void The_check_would_find_a_double()
    {
        UsesFloatingPoint(typeof(double)).ShouldBeTrue();
        UsesFloatingPoint(typeof(float?)).ShouldBeTrue();
        UsesFloatingPoint(typeof(IReadOnlyList<double>)).ShouldBeTrue();
        UsesFloatingPoint(typeof(double[])).ShouldBeTrue();
        UsesFloatingPoint(typeof(decimal)).ShouldBeFalse();
        UsesFloatingPoint(typeof(IReadOnlyList<decimal>)).ShouldBeFalse();
    }

    [Fact]
    public void Each_area_has_types_to_check()
    {
        foreach (var area in Areas)
        {
            TypesOf(area).ShouldNotBeEmpty(area);
        }
    }

    private static IEnumerable<Type> TypesOf(string area)
    {
        var assembly = area switch
        {
            "Domain" => typeof(Money).Assembly,
            "Application" => typeof(BillingService).Assembly,
            _ => typeof(SpotPriceGenerator).Assembly,
        };
        var ns = $"EnergyBillingEngine.{area}";
        return assembly.GetTypes().Where(t => t.Namespace is not null && t.Namespace.StartsWith(ns, StringComparison.Ordinal));
    }

    private static IEnumerable<(string Member, Type Type)> SignatureTypes(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(all))
        {
            yield return (field.Name, field.FieldType);
        }

        foreach (var property in type.GetProperties(all))
        {
            yield return (property.Name, property.PropertyType);
        }

        foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            yield return (method.Name, method is MethodInfo m ? m.ReturnType : typeof(void));
            foreach (var parameter in method.GetParameters())
            {
                yield return ($"{method.Name}({parameter.Name})", parameter.ParameterType);
            }
        }
    }

    private static bool UsesFloatingPoint(Type type)
    {
        if (type.HasElementType)
        {
            return UsesFloatingPoint(type.GetElementType()!);
        }

        return FloatingPoint.Contains(type)
            || (type.IsGenericType && type.GetGenericArguments().Any(UsesFloatingPoint));
    }
}
