using System;
using System.IO;
using System.Linq;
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
        check(project.Root.Element("PropertyGroup")?.Element("ApplicationIcon")?.Value==@"..\..\assets\app.ico","app embeds brand icon");
        // Verify multi-layer app.ico (16..256 px, 256x256 PNG) and synced brand assets
        byte[] ico=File.ReadAllBytes(Path.Combine(root,"assets","app.ico"));
        bool icoHeaderOk=ico.Length>=22&&BitConverter.ToUInt16(ico,0)==0&&BitConverter.ToUInt16(ico,2)==1;
        int icoCount=icoHeaderOk?BitConverter.ToUInt16(ico,4):0;
        var icoSizes=new System.Collections.Generic.HashSet<int>();
        bool has256Png=false;
        for(int i=0;i<icoCount&&6+16*(i+1)<=ico.Length;i++){
            int off=6+16*i;
            int w=ico[off]==0?256:ico[off], h=ico[off+1]==0?256:ico[off+1];
            uint sz=BitConverter.ToUInt32(ico,off+8), ptr=BitConverter.ToUInt32(ico,off+12);
            if(w==h&&ptr+sz<=(uint)ico.Length){
                icoSizes.Add(w);
                if(w==256&&sz>=8&&ico[ptr]==0x89&&ico[ptr+1]==0x50&&ico[ptr+2]==0x4E&&ico[ptr+3]==0x47)has256Png=true;
            }
        }
        check(icoHeaderOk&&new[]{16,24,32,48,64,128,256}.All(icoSizes.Contains)&&has256Png,
            "assets/app.ico contains all 7 icon layers (16..256 px) with PNG 256x256");
        check(File.ReadAllBytes(Path.Combine(root,"assets","icon.svg")).AsSpan()
            .SequenceEqual(File.ReadAllBytes(Path.Combine(root,"docs","assets","icon.svg"))),
            "docs/assets/icon.svg matches master assets/icon.svg");
        byte[] socialMedia=File.ReadAllBytes(Path.Combine(root,"docs","media","social-preview.png"));
        byte[] socialDocs=File.ReadAllBytes(Path.Combine(root,"docs","assets","social-preview.png"));
        int spW=socialMedia.Length>=24?System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(socialMedia.AsSpan(16,4)):0;
        int spH=socialMedia.Length>=24?System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(socialMedia.AsSpan(20,4)):0;
        check(spW==1280&&spH==640&&socialMedia.AsSpan().SequenceEqual(socialDocs),
            "Social preview PNG is 1280x640 and synced between docs/media and docs/assets");
        // Verify Inno Setup 6.7.1 modern dynamic installer script and referenced assets
        byte[] issBytes=File.ReadAllBytes(Path.Combine(root,"installer","CleanupStudio.iss"));
        check(issBytes.Length>=3&&issBytes[0]==0xEF&&issBytes[1]==0xBB&&issBytes[2]==0xBF,
            "installer/CleanupStudio.iss is UTF-8 with BOM for Cyrillic/Unicode localization");
        string issText=System.Text.Encoding.UTF8.GetString(issBytes,3,issBytes.Length-3);
        check(issText.Contains("WizardStyle=modern dynamic")&&
              issText.Contains(@"SetupIconFile={#RepoRoot}\assets\app.ico")&&
              issText.Contains(@"WizardImageFile={#RepoRoot}\installer\wizard-light.png")&&
              issText.Contains(@"WizardImageFileDynamicDark={#RepoRoot}\installer\wizard-dark.png")&&
              issText.Contains(@"WizardSmallImageFile={#RepoRoot}\installer\wizard-small-light.png")&&
              issText.Contains(@"WizardSmallImageFileDynamicDark={#RepoRoot}\installer\wizard-small-dark.png")&&
              issText.Contains("WizardImageBackColor=none")&&
              issText.Contains("WizardSmallImageBackColor=none")&&
              issText.Contains("ShowLanguageDialog=auto")&&
              issText.Contains(@"compiler:Languages\Russian.isl")&&
              issText.Contains("AppUserModelID: \"youuma1.CleanupStudio\""),
            "installer/CleanupStudio.iss uses Inno Setup 6.7.1 modern dynamic style, icons, AppUserModelID and localization");
        foreach(string art in new[]{"wizard-light.png","wizard-dark.png","wizard-small-light.png","wizard-small-dark.png"}){
            byte[] png=File.ReadAllBytes(Path.Combine(root,"installer",art));
            check(png.Length>100&&png[0]==0x89&&png[1]==0x50&&png[2]==0x4E&&png[3]==0x47,"installer/"+art+" is a valid PNG");
        }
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
