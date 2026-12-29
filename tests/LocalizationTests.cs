using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using CleanupStudio;

internal static class LocalizationTests {
    static void Require(bool ok,string message){
        if(!ok)throw new InvalidOperationException("Localization: "+message);
    }

    static Dictionary<string,string> Read(string path){
        using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
        Dictionary<string,string> values=new(StringComparer.Ordinal);
        var folded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in doc.RootElement.EnumerateObject()){
            string value=entry.Value.GetString();
            string context=Path.GetFileName(path)+" / "+entry.Name;
            Require(!string.IsNullOrWhiteSpace(entry.Name)&&!string.IsNullOrWhiteSpace(value),"blank "+context);
            Require(values.TryAdd(entry.Name,value),"duplicate "+context);
            Require(folded.Add(entry.Name),"case-insensitive duplicate "+context);
            Require(!Regex.IsMatch(value,@"<\s*(?:/?[a-zA-Z]|[!?])[^>]*>"),"markup "+context);
        }
        return values;
    }

    static string[] Placeholders(string value){
        var matches=Regex.Matches(value,@"\{[^{}]+\}");
        Require(matches.Count*2==value.Count(c=>c is '{' or '}'),"malformed placeholder in "+value);
        return matches.Select(m=>m.Value).Order(StringComparer.Ordinal).ToArray();
    }

    static void SameKeys(IEnumerable<string> expected,IEnumerable<string> actual,string file){
        var missing=expected.Except(actual).ToList();
        var extra=actual.Except(expected).ToList();
        Require(missing.Count+extra.Count==0,file+" missing ["+string.Join(", ",missing)+"] extra ["+string.Join(", ",extra)+"]");
    }

    internal static void Run(){
        string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\..\..\.."));
        string dir=Path.Combine(root,"locales");
        string[] languages=["en","ru","de","es","fr","zh-CN","ja","pt-BR","cs"];
        SameKeys(languages,Read(Path.Combine(dir,"metadata.json")).Keys,"metadata");
        SameKeys(languages.Append("metadata"),Directory.GetFiles(dir,"*.json").Select(Path.GetFileNameWithoutExtension),"locales");
        var english=Read(Path.Combine(dir,"en.json"));
        foreach(var key in new[]{"Update failed without a clear reason","Update cancelled before completion",
            "Update timed out before finishing","Restart Windows to finish the update",
            "adminRequired","appRunning","network","hashMismatch","rateLimited","dependencyConflict","versionUnchanged"})
            Require(english.ContainsKey(key),"missing update reason key "+key);
        foreach(string lang in languages){
            Require(L.Resolve(lang)==lang,"explicit choice "+lang);
            var strings=Read(Path.Combine(dir,lang+".json"));
            SameKeys(english.Keys,strings.Keys,lang);
            if(lang!="en")foreach(var key in new[]{
                "Update failed without a clear reason","Update cancelled before completion",
                "Update timed out before finishing","Restart Windows to finish the update",
                "Hard link \u00b7 read only",
                "Equal sizes are sampled at the start, middle and end (64 KiB each). Copies require a full SHA-256 match.",
                "Size on disk",
                "Folders","Why disk properties differ","Skipped reparse points","Volume usage explained",
                "Oldest","Purge older than","Restore conflict",
                "Disk available",
                "Disk busy",
                "Status unknown",
                "Save your work first. wsl --shutdown stops all running WSL distributions.",
                "Multi-Drive Overview",
                "Snapshot Diff",
                "Snapshot",
                "Compare",
                "AI models",
                "Disk images",
                "Insufficient measurements for forecast",
                "Models and caches",
                "Config"
            })Require(strings[key]!=english[key],lang+" untranslated "+key);
            L.Use(lang);
            Require(strings.All(p=>L.T(p.Key)==p.Value),lang+" embedded");
            foreach(var (key,value) in strings)
                Require(Placeholders(english[key]).SequenceEqual(Placeholders(value)),lang+" placeholders "+key);
            string[] forms=lang switch {
                "en"=>["one","other"], "ru"=>["one","few","many"], "cs"=>["one","few","other"], _=>[]
            };
            foreach(string prefix in english.Keys.Where(k=>k.EndsWith(".one",StringComparison.Ordinal)).Select(k=>k[..^3])){
                var translations=forms.Select(form=>strings[prefix+form]).ToArray();
                Require(translations.Distinct().Count()==forms.Length,lang+" indistinguishable plurals "+prefix);
                foreach(string text in translations)
                    Require(Placeholders(text).SequenceEqual(Placeholders(translations[0])),lang+" plural placeholders "+prefix);
            }
        }
        L.Use("en");
        Require(english.ContainsKey("file.count.one"),"missing file count");
        foreach(var (culture,expected) in new[]{
            ("ru-RU","ru"),("fr-CA","fr"),("cs-CZ","cs"),("es-MX","es"),("ja-JP","ja"),
            ("de-AT","de"),("zh-Hans","zh-CN"),("zh-Hant","en"),("zh-HK","en"),("zh-TW","en"),("fi-FI","en")
        })Require(L.Resolve(culture)==expected,"Windows culture "+culture);
        string ui=Path.Combine(root,"ui");
        foreach(string path in Directory.GetFiles(ui,"*.svelte").Concat(Directory.GetFiles(ui,"*.ts"))){
            string code=File.ReadAllText(path);
            CheckKeys(path,code,@"\bt",english);
            if(path.EndsWith(".svelte"))CheckMarkup(path,code);
        }
        foreach(string path in Directory.GetFiles(ui,"*.ts"))
            CheckProseLiterals(path,RemoveTCalls(StripComments(File.ReadAllText(path))),english);
        foreach(string path in Directory.GetFiles(ui,"*.svelte")){
            string markup=Regex.Replace(File.ReadAllText(path),@"(?s)<(style|script)\b.*?</\1>|<!--.*?-->","");
            foreach(string expression in Expressions(markup))
                CheckProseLiterals(path,RemoveTCalls(expression),english);
        }
        foreach(string project in new[]{"App","Core"})
            foreach(string path in Directory.GetFiles(Path.Combine(root,"src",project),"*.cs"))
                CheckKeys(path,File.ReadAllText(path),@"\bL\.T",english);
    }

    static void CheckKeys(string path,string code,string function,Dictionary<string,string> english){
        // Only literal keys. Dynamic plural suffixes are checked as families above.
        foreach(Match match in Regex.Matches(code,function+"""\s*\(\s*(['"])((?:\\.|(?!\1).)*)\1\s*(?=[,)])""")){
            string key=Regex.Unescape(match.Groups[2].Value);
            Require(english.ContainsKey(key),Path.GetFileName(path)+" unregistered key "+key);
        }
    }

    static void CheckMarkup(string path,string code){
        string markup=Regex.Replace(code,@"(?s)<(style|script)\b.*?</\1>|<!--.*?-->","");
        // Strip embedded Svelte expressions from the inside out before inspecting text nodes.
        while(true){
            string next=Regex.Replace(markup,@"\{[^{}]*\}","@");
            if(next==markup)break;
            markup=next;
        }
        foreach(Match m in Regex.Matches(markup,"""(?:>|^)([^<>]+)(?=<|$)|\b(?:title|placeholder|aria-label|aria-description|alt)\s*=\s*['"]([^'"]+)['"]""")){
            string text=(m.Groups[1].Value+m.Groups[2].Value).Trim();
            // Product names, protocol identifiers, units and keyboard legends.
            string prose=Regex.Replace(text,@"--include-unknown|\bv(?=[@\d])|\b(?:AI Radar|FileGuard ACL|Ctrl K|GPU|Workshop|WSL2|Docker|PID|HKLM|UAC|HTML|JSON|TXT|Δ)\b","");
            Require(!Regex.IsMatch(prose,@"\p{L}"),Path.GetFileName(path)+" hardcoded UI text "+text);
        }
    }

    static string StripComments(string code){
        code=Regex.Replace(code,@"(?s)/\*.*?\*/","");
        return Regex.Replace(code,@"//[^\r\n]*","");
    }

    static string RemoveTCalls(string text)=>
        Regex.Replace(text,@"\bt\(\s*(['""])(?:\\.|(?!\1).)*\1\s*[,)]","t()");

    static IEnumerable<string> Expressions(string markup){
        for(int i=0;i<markup.Length;i++){
            if(markup[i]!='{')continue;
            int depth=1;char quote='\0';bool escaped=false;
            int j=i+1;
            for(;j<markup.Length&&depth>0;j++){
                char c=markup[j];
                if(quote!='\0'){
                    if(escaped){escaped=false;continue;}
                    if(c=='\\'){escaped=true;continue;}
                    if(c==quote)quote='\0';
                }else if(c=='\''||c=='"'){
                    quote=c;
                }else if(c=='{')depth++;
                else if(c=='}')depth--;
            }
            if(depth==0){
                yield return markup.Substring(i+1,j-i-2);
                i=j-1;
            }
        }
    }

    static void CheckProseLiterals(string path,string code,Dictionary<string,string> english){
        foreach(Match match in Regex.Matches(code,"""(['"])((?:\\.|(?!\1).)*?)\1""")){
            string raw=match.Groups[2].Value;
            string value;
            try{value=Regex.Unescape(raw);}catch{value=raw;}
            if(!value.Any(char.IsLetter))continue;
            bool prose=value.Any(char.IsWhiteSpace)||value.Any(c=>c>127&&char.IsLetter(c));
            if(!prose)continue;
            if(english.ContainsKey(value)||english.ContainsKey(raw))continue;
            if(value.StartsWith("Cleanup Studio",StringComparison.Ordinal)||
               value.Contains("Segoe UI",StringComparison.Ordinal)||
               value.StartsWith("px ",StringComparison.Ordinal)||
               value.Contains("PROBE",StringComparison.Ordinal))continue;
            if(Regex.IsMatch(value,@"^[MLHVCSQTAZmlhvcsqtaz0-9\s.,+\-]+$"))continue;
            // CSS classes, SVG data, selectors and protocol strings contain technical punctuation.
            if(value.IndexOfAny(new[]{'.','/','#','[',']',',','=','(',')',':',';','<','>','&','|','{','}','$'})>=0)continue;
            // Lowercase class-name lists such as "tag dup" and "badge critical".
            if(value.All(c=>char.IsLower(c)||char.IsDigit(c)||c=='-'||c==' '))continue;
            Require(false,Path.GetFileName(path)+" hardcoded literal "+value);
        }
    }
}
