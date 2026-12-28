using System.Reflection;
using System.Text.RegularExpressions;
using Statsarr.Helpers;
using Xunit;

namespace Statsarr.Tests;

public class ServiceIconsTests
{
    [Fact]
    public void LogosUseOnlyTheSharedGradients()
    {
        var logos = typeof(ServiceIcons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.Name != nameof(ServiceIcons.Gradients)).Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.All(logos, logo => Assert.DoesNotContain("Gradient", logo));
        var used = logos.SelectMany(l => Regex.Matches(l, @"url\(#([^)]+)\)")).Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(used);
        Assert.All(used, id => Assert.Contains($"id=\"{id}\"", ServiceIcons.Gradients));
    }
}
