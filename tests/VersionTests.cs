using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CleanupStudio;

internal static class VersionTests {
    internal static void Run(Action<bool,string> check){
        string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\..\..\.."));
        string version=ReleaseChecker.CurrentVersion;
        string Read(string relative)=>File.ReadAllText(Path.Combine(root,relative));
        foreach(string name in new[]{"index.html","index.css","main.js"}){
            using var stream=Shell.WebAsset("ui/"+name+(name=="index.html"?"":".pack"));
            using var actual=new MemoryStream();
            stream.CopyTo(actual);
            check(actual.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root,"ui","bundle",name))),
                "Embedded UI matches Vite output "+name);
        }
        var project=XDocument.Parse(Read("src/App/App.csproj"));
        check(project.Root.Element("PropertyGroup")?.Element("ApplicationManifest")?.Value=="app.manifest","app uses explicit manifest");
        XNamespace asm="urn:schemas-microsoft-com:asm.v3";
        var level=XDocument.Parse(Read("src/App/app.manifest")).Root.Element(asm+"trustInfo")?
            .Element(asm+"security")?.Element(asm+"requestedPrivileges")?.Element(asm+"requestedExecutionLevel");
        check((string)level?.Attribute("level")=="asInvoker"&&(string)level?.Attribute("uiAccess")=="false","app runs as invoker without UI access");
        check(Regex.IsMatch(Read("Directory.Build.props"),$"<Version>{Regex.Escape(version)}</Version>"),"release version matches Directory.Build.props");
        check((string)System.Text.Json.Nodes.JsonNode.Parse(Read("ui/package.json"))["version"]==version&&
              (string)System.Text.Json.Nodes.JsonNode.Parse(Read("ui/package-lock.json"))["version"]==version,"release version matches UI package manifests");
        check(Read("ui/demo/rpc.ts").Contains($"version:'{version}'"),"demo displays release version");
        // Package managers target published archives until CI supplies the new hashes.
        var scoop=System.Text.Json.Nodes.JsonNode.Parse(Read("packaging/scoop/cleanup-studio.json"));
        string packagedVersion=(string)scoop["version"];
        check(packagedVersion==version,"package version matches release");
        foreach(string file in Directory.GetFiles(Path.Combine(root,"packaging","winget"),"*.yaml")){
            string text=File.ReadAllText(file);
            check(Regex.IsMatch(text,$@"(?m)^PackageVersion: {Regex.Escape(packagedVersion)}\r?$"),Path.GetFileName(file)+" package version");
        }
        string installer=Read(Path.Combine("packaging","winget","youuma1.CleanupStudio.installer.yaml")).Replace("\r\n","\n");
        check(Regex.Matches(installer,@"(?m)^- Architecture: ").Count==2&&
            Regex.Matches(installer,@"(?m)^  InstallerSha256: ").Count==2,"Exactly two WinGet architectures and checksums");
        foreach(string arch in new[]{"x64","arm64"}){
            var package=scoop["architecture"][arch=="x64"?"64bit":arch];
            string url=$"https://github.com/youuma1/cleanup-studio/releases/download/v{packagedVersion}/Standalone-{arch}.zip";
            string hash=(string)package["hash"];
            check((string)package["url"]==url&&Regex.IsMatch(hash,"^[0-9a-fA-F]{64}$"),"Scoop URL and SHA-256 for "+arch);
            check(installer.Contains($"- Architecture: {arch}\n  InstallerUrl: {url}\n  InstallerSha256: {hash.ToUpperInvariant()}"),"WinGet matches Scoop URL and SHA-256 for "+arch);
        }
        string site=Read(Path.Combine("docs","index.html"));
        check(site.Contains($"\"softwareVersion\": \"{version}\"")&&site.Contains($"v{version}")&&
              !site.Contains("v1.0.0")&&!site.Contains("v1.1.0")&&!site.Contains("v1.2.0"),"public site version matches release version");
        check(Regex.IsMatch(Read("CHANGELOG.md"),$@"(?m)^## \[{Regex.Escape(version)}\]"),"CHANGELOG has the release version");
        check(Read("SECURITY.md").Contains($"latest {Version.Parse(version).ToString(2)}.x"),"security policy references the current release line");
    }
}
