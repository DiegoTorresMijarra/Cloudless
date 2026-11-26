using System.Xml.Linq;

namespace DeviceCloud.Architecture.Tests;

public enum ReferenceKind { Package, Framework }

/// <summary>A package or framework reference of a project; <see cref="Source"/> is the file that declares it.</summary>
public sealed record PackageRef(ReferenceKind Kind, string Name, string Source);

/// <summary>
/// What a csproj pulls in, read from XML (no restore needed): its Sdk attribute, its PackageReference and
/// FrameworkReference items, and the same items inherited from every Directory.Build.props/targets (and
/// Directory.Packages.props GlobalPackageReference) found from its folder up to the root.
/// </summary>
public sealed record ProjectManifest(string Name, IReadOnlyList<string> Sdks, IReadOnlyList<PackageRef> References)
{
    public static ProjectManifest Load(string csprojPath, string rootDir)
    {
        var name = Path.GetFileNameWithoutExtension(csprojPath);
        var doc = XDocument.Load(csprojPath);
        var sdks = new List<string>();
        if (doc.Root?.Attribute("Sdk") is { } sdk)
            sdks.AddRange(sdk.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        sdks.AddRange(doc.Descendants("Sdk").Select(e => (string?)e.Attribute("Name")).OfType<string>());

        var refs = new List<PackageRef>();
        refs.AddRange(ReadItems(doc, csprojPath));

        var root = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar);
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(csprojPath))!);
        while (dir is not null)
        {
            foreach (var file in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                var path = Path.Combine(dir.FullName, file);
                if (File.Exists(path))
                    refs.AddRange(ReadItems(XDocument.Load(path), path));
            }
            if (string.Equals(dir.FullName.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.Ordinal))
                break;
            dir = dir.Parent;
        }
        return new ProjectManifest(name, sdks, refs);
    }

    private static IEnumerable<PackageRef> ReadItems(XDocument doc, string path)
    {
        foreach (var e in doc.Descendants())
        {
            var include = (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update");
            if (include is null) continue;
            switch (e.Name.LocalName)
            {
                case "PackageReference" or "GlobalPackageReference":
                    yield return new PackageRef(ReferenceKind.Package, include, path);
                    break;
                case "FrameworkReference":
                    yield return new PackageRef(ReferenceKind.Framework, include, path);
                    break;
            }
        }
    }
}
