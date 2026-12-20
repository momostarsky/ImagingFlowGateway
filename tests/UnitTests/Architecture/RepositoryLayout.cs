using System.Xml.Linq;

namespace ImagingFlow.Gateway.UnitTests.Architecture;

internal static class RepositoryLayout
{
    public static string Root { get; } = FindRoot();

    public static string SrcDirectory => Path.Combine(Root, "src");

    public static string ModuleProjectPath(string moduleName) =>
        Path.Combine(SrcDirectory, "ImagingFlow.Gateway.Modules", moduleName, $"ImagingFlow.Gateway.{moduleName}.csproj");

    public static string HostProjectPath(string hostName) =>
        Path.Combine(SrcDirectory, $"ImagingFlow.Gateway.{hostName}", $"ImagingFlow.Gateway.{hostName}.csproj");

    public static IReadOnlyList<string> ReadProjectReferences(string projectPath)
    {
        var document = XDocument.Load(projectPath);
        return document
            .Descendants("ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Path.GetFileNameWithoutExtension(value!.Replace('\\', '/')))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> FindProjectFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ImagingFlowGateway.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing ImagingFlowGateway.sln.");
    }
}
