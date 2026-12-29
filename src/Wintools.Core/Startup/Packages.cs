using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Wintools.Core.Startup;

/// <param name="FamilyName">Identifies the app across versions.</param>
public sealed record PackageInfo(string FamilyName, string Name, string? Publisher, string Folder, bool IsSystem, XElement Manifest)
{
    /// <summary>All extensions of a category, no matter which version of the format they were written in.</summary>
    public IEnumerable<XElement> Extensions(string category) =>
        Manifest.Descendants().Where(e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == category);
}

/// <summary>Apps from the Store and other packages. What they add to Windows is only in their manifests.</summary>
public static class Packages
{
    public static IReadOnlyList<PackageInfo> List() =>
        [.. new PackageManager().FindPackagesForUser("").AsParallel().Select(Read).OfType<PackageInfo>()];

    private static PackageInfo? Read(Package package)
    {
        try
        {
            if (package.IsFramework || package.IsResourcePackage)
                return null;
            var folder = package.InstalledPath;
            var manifest = Path.Combine(folder, "AppxManifest.xml");
            return File.Exists(manifest)
                ? new PackageInfo(package.Id.FamilyName, package.DisplayName is { Length: > 0 } name ? name : package.Id.Name,
                    package.PublisherDisplayName is { Length: > 0 } publisher ? publisher : null, folder,
                    package.SignatureKind == PackageSignatureKind.System, XDocument.Load(manifest).Root!)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or COMException)
        {
            // Packages that are being updated or are damaged.
            return null;
        }
    }
}

public static class PackageStartup
{
    private const string StatePath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    public static IEnumerable<StartupItem> List(IEnumerable<PackageInfo> packages)
    {
        foreach (var package in packages)
        {
            foreach (var task in package.Extensions("windows.startupTask").SelectMany(e => e.Elements()))
            {
                if ((string?)task.Attribute("TaskId") is not { } id)
                    continue;
                using var key = Registry.CurrentUser.OpenSubKey($@"{StatePath}\{package.FamilyName}\{id}");
                var enabled = key?.GetValue("State") is int state ? state is 2 or 4 : (string?)task.Attribute("Enabled") == "true";
                yield return new StartupItem(StartupKind.StoreApp, Scope.User, package.FamilyName, id, package.Name)
                {
                    Company = package.Publisher,
                    Command = package.FamilyName,
                    Program = (string?)task.Parent?.Attribute("Executable") is { } program ? Path.Combine(package.Folder, program) : null,
                    IsEnabled = enabled,
                    IsPartOfWindows = package.IsSystem,
                };
            }
        }
    }

    public static void SetEnabled(string familyName, string id, bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{StatePath}\{familyName}\{id}");
        // 1 is "turned off by the user", 2 is "on".
        key.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
        if (enabled)
            key.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
    }
}
