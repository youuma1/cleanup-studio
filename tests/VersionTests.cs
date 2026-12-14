using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CleanupStudio;

internal static class VersionTests {
    internal static void Run(Action<bool,string> check){
        string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\..\..\.."));
        string version=ReleaseChecker.CurrentVersion;
        string Read(string relative)=>File.ReadAllText(Path.Combine(root,relative));
        check(Regex.IsMatch(Read("Directory.Build.props"),$"<Version>{Regex.Escape(version)}</Version>"),"release version matches Directory.Build.props");
        check(Read("ui/package.json").Contains($"\"version\":\"{version}\"")&&
              Read("ui/package-lock.json").Contains($"\"version\":\"{version}\""),"release version matches UI package manifests");
        foreach(string file in Directory.GetFiles(Path.Combine(root,"packaging","winget"),"*.yaml")){
            string text=File.ReadAllText(file);
            check(text.Contains($"PackageVersion: {version}"),Path.GetFileName(file)+" package version");
        }
        string installer=Read(Path.Combine("packaging","winget","youuma1.CleanupStudio.installer.yaml"));
        check(installer.Contains($"/download/v{version}/Standalone-x64.zip")&&installer.Contains($"/download/v{version}/Standalone-arm64.zip"),"WinGet installer URLs use release version");
        string site=Read(Path.Combine("docs","index.html"));
        check(site.Contains($"\"softwareVersion\": \"{version}\"")&&site.Contains($"v{version}")&&
              !site.Contains("v1.0.0")&&!site.Contains("v1.1.0"),"public site version matches release version");
        check(Regex.IsMatch(Read("CHANGELOG.md"),$@"(?m)^## {Regex.Escape(version)}\b"),"CHANGELOG has the release version");
        check(Read("SECURITY.md").Contains("latest 1.1.x"),"security policy references the current release line");
    }
}
