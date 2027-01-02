using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace CleanupStudio;

internal static class NetworkDiagnostics {
    internal const int MaxHostsBytes=2*1024*1024;
    internal const int MaxHostsLines=10000;

    internal sealed class HostsSummary(bool exists,long sizeBytes,int activeEntries,int duplicateHosts,int commentLines,int anomalyCount,bool truncated,bool hostsIcsExists=false){
        [JsonPropertyName("exists")] public bool Exists=>exists;
        [JsonPropertyName("sizeBytes")] public long SizeBytes=>sizeBytes;
        [JsonPropertyName("activeEntries")] public int ActiveEntries=>activeEntries;
        [JsonPropertyName("duplicateHosts")] public int DuplicateHosts=>duplicateHosts;
        [JsonPropertyName("commentLines")] public int CommentLines=>commentLines;
        [JsonPropertyName("anomalyCount")] public int AnomalyCount=>anomalyCount;
        [JsonPropertyName("truncated")] public bool Truncated=>truncated;
        [JsonPropertyName("hostsIcsExists")] public bool HostsIcsExists=>hostsIcsExists;
    }

    internal sealed class ProxySummary(bool envProxySet,string[] envProxyVars,bool winInetEnabled,bool winInetAutoConfig,string winInetAutoConfigScheme,bool credentialsDetected){
        [JsonPropertyName("envProxySet")] public bool EnvProxySet=>envProxySet;
        [JsonPropertyName("envProxyVars")] public string[] EnvProxyVars=>envProxyVars;
        [JsonPropertyName("winInetEnabled")] public bool WinInetEnabled=>winInetEnabled;
        [JsonPropertyName("winInetAutoConfig")] public bool WinInetAutoConfig=>winInetAutoConfig;
        [JsonPropertyName("winInetAutoConfigScheme")] public string WinInetAutoConfigScheme=>winInetAutoConfigScheme;
        [JsonPropertyName("credentialsDetected")] public bool CredentialsDetected=>credentialsDetected;
    }

    internal sealed class NetworkReport(HostsSummary hosts,ProxySummary proxy,string dnsGuidance){
        [JsonPropertyName("hosts")] public HostsSummary Hosts=>hosts;
        [JsonPropertyName("proxy")] public ProxySummary Proxy=>proxy;
        [JsonPropertyName("dnsGuidance")] public string DnsGuidance=>dnsGuidance;
    }

    internal static HostsSummary ParseHosts(string content,long sizeBytes,bool truncated=false,bool hostsIcsExists=false){
        if(content==null)return new HostsSummary(false,0,0,0,0,0,false,hostsIcsExists);
        string clean=content.TrimStart('\uFEFF');
        int active=0,dups=0,comments=0,anomalies=0,lines=0;
        var seenHosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var sr=new StringReader(clean);
        while(sr.ReadLine() is string raw){
            lines++;
            if(lines>MaxHostsLines){truncated=true;break;}
            string line=raw.Trim();
            if(line.Length==0)continue;
            if(line.StartsWith('#')){comments++;continue;}
            int hash=line.IndexOf('#');
            if(hash>=0)line=line.Substring(0,hash).Trim();
            if(line.Length==0)continue;
            if(line.Length>1024){anomalies++;continue;}
            var parts=line.Split([' ','\t'],StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length<2){anomalies++;continue;}
            string ipToken=parts[0];
            int pct=ipToken.IndexOf('%'); // strip IPv6 zone index
            if(pct>0)ipToken=ipToken.Substring(0,pct);
            if(!IPAddress.TryParse(ipToken,out _)){anomalies++;continue;}
            bool hostOk=true;
            for(int i=1;i<parts.Length;i++){
                string h=parts[i];
                if(h.Length>253||h.IndexOfAny(['/','\\',':','?','@'])>=0){hostOk=false;break;}
            }
            if(!hostOk){anomalies++;continue;}
            for(int i=1;i<parts.Length;i++){
                active++;
                if(!seenHosts.Add(parts[i]))dups++;
            }
        }
        return new HostsSummary(true,sizeBytes,active,dups,comments,anomalies,truncated,hostsIcsExists);
    }

    static string DetectPacScheme(string pac){
        if(string.IsNullOrWhiteSpace(pac))return "";
        string t=pac.Trim();
        if(t.StartsWith("https://",StringComparison.OrdinalIgnoreCase))return "https";
        if(t.StartsWith("http://",StringComparison.OrdinalIgnoreCase))return "http";
        return "other";
    }

    static readonly string[] ProxyEnvNames=["HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY"];

    internal static ProxySummary InspectProxy(Func<string,string> envReader=null,Func<string,object> winInetReader=null){
        envReader??=Environment.GetEnvironmentVariable;
        var setVars=new List<string>();
        bool creds=false;
        foreach(string name in ProxyEnvNames){
            string val=envReader(name)??envReader(name.ToLowerInvariant());
            if(string.IsNullOrWhiteSpace(val))continue;
            setVars.Add(name);
            if(SupportBundle.ContainsSecret(val)||val.Contains('@'))creds=true;
        }
        bool winInetEnabled=false,winInetAuto=false;
        string pacScheme="";
        if(winInetReader!=null){
            winInetEnabled=winInetReader("ProxyEnable") is int pe&&pe!=0;
            string pac=winInetReader("AutoConfigURL") as string;
            winInetAuto=!string.IsNullOrWhiteSpace(pac);
            pacScheme=DetectPacScheme(pac);
            string srv=winInetReader("ProxyServer") as string;
            if(!string.IsNullOrEmpty(srv)&&(SupportBundle.ContainsSecret(srv)||srv.Contains('@')))creds=true;
            if(!string.IsNullOrEmpty(pac)&&(SupportBundle.ContainsSecret(pac)||pac.Contains('@')))creds=true;
        }else{
            try{
                using var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
                if(k!=null){
                    winInetEnabled=k.GetValue("ProxyEnable") is int pe&&pe!=0;
                    string pac=k.GetValue("AutoConfigURL") as string;
                    winInetAuto=!string.IsNullOrWhiteSpace(pac);
                    pacScheme=DetectPacScheme(pac);
                    string srv=k.GetValue("ProxyServer") as string;
                    if(!string.IsNullOrEmpty(srv)&&(SupportBundle.ContainsSecret(srv)||srv.Contains('@')))creds=true;
                    if(!string.IsNullOrEmpty(pac)&&(SupportBundle.ContainsSecret(pac)||pac.Contains('@')))creds=true;
                }
            }catch{}
        }
        return new ProxySummary(setVars.Count>0,setVars.ToArray(),winInetEnabled,winInetAuto,pacScheme,creds);
    }

    internal static NetworkReport Inspect(string hostsPathOverride=null,Func<string,string> envReader=null,Func<string,object> winInetReader=null){
        string hostsPath=hostsPathOverride??Path.Combine(Environment.SystemDirectory,"drivers","etc","hosts");
        bool icsExists=false;
        try{
            string dir=Path.GetDirectoryName(hostsPath);
            if(!string.IsNullOrEmpty(dir))icsExists=File.Exists(Path.Combine(dir,"hosts.ics"));
        }catch{}
        HostsSummary hosts;
        try{
            if(File.Exists(hostsPath)){
                var fi=new FileInfo(hostsPath);
                long size=fi.Length;
                bool trunc=size>MaxHostsBytes;
                using var fs=new FileStream(hostsPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                int toRead=(int)Math.Min(size,MaxHostsBytes);
                byte[] buf=new byte[toRead];
                int got=fs.ReadAtLeast(buf,toRead,false);
                hosts=ParseHosts(System.Text.Encoding.UTF8.GetString(buf,0,got),size,trunc,icsExists);
            }else{
                hosts=new HostsSummary(false,0,0,0,0,0,false,icsExists);
            }
        }catch{
            hosts=new HostsSummary(false,0,0,0,0,0,false,icsExists);
        }
        var proxy=InspectProxy(envReader,winInetReader);
        return new NetworkReport(hosts,proxy,"Read-only status. Inspect or flush DNS only manually via ipconfig /displaydns or ipconfig /flushdns.");
    }
}
