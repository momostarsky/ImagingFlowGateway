using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ImagingFlow.Gateway.ApiHost.Resources;

namespace ImagingFlow.Gateway.UnitTests.Ui;

/// <summary>
/// 验证管理界面三语资源文件的键集、占位符一致性及关键运行时资源可加载。
/// </summary>
public sealed class LocalizationResourceTests
{
    private static readonly string[] ResourceFiles =
    [
        "SharedResources.resx",
        "SharedResources.zh-CN.resx",
        "SharedResources.en.resx",
        "SharedResources.es.resx",
    ];

    [Fact]
    public void ResourceFiles_HaveIdenticalKeysAndNonEmptyValues()
    {
        var resourcesDirectory = Path.Combine(FindRepositoryRoot(), "src", "ImagingFlow.Gateway.ApiHost", "Resources");
        var expected = ReadResource(Path.Combine(resourcesDirectory, ResourceFiles[0]));

        Assert.NotEmpty(expected);
        foreach (var fileName in ResourceFiles.Skip(1))
        {
            var actual = ReadResource(Path.Combine(resourcesDirectory, fileName));

            Assert.Equal(expected.Keys.OrderBy(key => key, StringComparer.Ordinal),
                actual.Keys.OrderBy(key => key, StringComparer.Ordinal));
            Assert.All(actual, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"{fileName}:{pair.Key}"));
        }

        Assert.All(expected, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"default:{pair.Key}"));
    }

    [Fact]
    public void ResourceFiles_HaveMatchingFormatPlaceholders()
    {
        var resourcesDirectory = Path.Combine(FindRepositoryRoot(), "src", "ImagingFlow.Gateway.ApiHost", "Resources");
        var defaultResources = ReadResource(Path.Combine(resourcesDirectory, ResourceFiles[0]));
        var placeholderPattern = new Regex(@"\{[0-9]+(?:[^}]*)\}", RegexOptions.Compiled);

        foreach (var fileName in ResourceFiles.Skip(1))
        {
            var localized = ReadResource(Path.Combine(resourcesDirectory, fileName));
            foreach (var (key, value) in localized)
            {
                var expectedPlaceholders = placeholderPattern.Matches(defaultResources[key])
                    .Select(match => match.Value)
                    .OrderBy(item => item, StringComparer.Ordinal)
                    .ToArray();
                var actualPlaceholders = placeholderPattern.Matches(value)
                    .Select(match => match.Value)
                    .OrderBy(item => item, StringComparer.Ordinal)
                    .ToArray();

                Assert.Equal(expectedPlaceholders, actualPlaceholders);
            }
        }
    }

    [Fact]
    public void ResourceManager_LoadsSupportedCultures()
    {
        var manager = new ResourceManager(
            "ImagingFlow.Gateway.ApiHost.Resources.SharedResources",
            typeof(SharedResources).Assembly);

        foreach (var cultureName in new[] { "zh-CN", "en", "es" })
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            var value = manager.GetString("Nav.Dashboard", culture);
            Assert.False(string.IsNullOrWhiteSpace(value), $"Nav.Dashboard missing for {cultureName}");
        }

        var english = manager.GetString("Nav.Dashboard", CultureInfo.GetCultureInfo("en"));
        var spanish = manager.GetString("Nav.Dashboard", CultureInfo.GetCultureInfo("es"));
        var chinese = manager.GetString("Nav.Dashboard", CultureInfo.GetCultureInfo("zh-CN"));
        Assert.NotEqual(english, spanish);
        Assert.NotEqual(english, chinese);
    }

    private static Dictionary<string, string> ReadResource(string path)
    {
        Assert.True(File.Exists(path), $"Resource file not found: {path}");
        var document = XDocument.Load(path);
        return document.Root!
            .Elements("data")
            .ToDictionary(
                element => element.Attribute("name")!.Value,
                element => element.Element("value")?.Value ?? string.Empty,
                StringComparer.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ImagingFlowGateway.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("Unable to locate repository root containing ImagingFlowGateway.sln.");
        }

        return directory.FullName;
    }
}
