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
        foreach(var entry in doc.RootElement.EnumerateObject()){
            string value=entry.Value.GetString();
            string context=Path.GetFileName(path)+" / "+entry.Name;
            Require(!string.IsNullOrWhiteSpace(entry.Name)&&!string.IsNullOrWhiteSpace(value),"blank "+context);
            Require(values.TryAdd(entry.Name,value),"duplicate "+context);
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
        foreach(string lang in languages){
            Require(L.Resolve(lang)==lang,"explicit choice "+lang);
            var strings=Read(Path.Combine(dir,lang+".json"));
            SameKeys(english.Keys,strings.Keys,lang);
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
}
