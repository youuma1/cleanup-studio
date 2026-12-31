using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace CleanupStudio;
internal sealed partial class TweakHistoryStore {
    internal sealed record Inspection(string Id,bool On=false,bool Saved=false,bool Conflict=false,string Reason=null,
        bool MatchesBefore=false,bool MatchesAfter=false,bool MatchesDesired=false,bool BuildChanged=false,
        string Stage=null,string UserPolicy=null,string MachinePolicy=null){
        internal Snapshot[] Values {get;init;}
        internal bool Drift=>Saved&&Stage!=null&&!MatchesDesired;
    }
    static string Display(Snapshot value){
        if(value.NativeType==null)return value.KeyExists?"missingValue":"missingKey";
        var data=Convert.FromBase64String(value.RawBase64);
        if(value.NativeType==4&&data.Length==4)return BitConverter.ToUInt32(data).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(value.NativeType!=1)return "Unavailable";
        var text=Encoding.Unicode.GetString(data);
        return JsonSerializer.Serialize(text.EndsWith('\0')?text[..^1]:text);
    }
    static bool Conflicts(Operation op,Snapshot[] now)=>now.Where((s,i)=>
        !Original(s,op.Entries[i])&&s!=op.Entries[i].After).Any();
    static string PreviewValue(RegistryTarget target,Snapshot current){
        try{return Display(Snapshot.Target(target,current));}
        catch(System.IO.InvalidDataException){return "Unavailable";}
        catch(DecoderFallbackException){return "Unavailable";}
    }
    internal Func<Definition,Snapshot[],bool,object> Inspector(bool privacy){
        var log=Operations();
        var legacy=Load();
        return (d,now,undo)=>{
            if(privacy)return null;
            var old=legacy.GetValueOrDefault(d.Id);
            var op=log.GetValueOrDefault(d.Id);
            return d.Targets.Select((t,i)=>{
                var current=now?[i];
                var before=op!=null?Display(op.Entries[i].Before):old!=null?
                    old.Before?.Json??(old.MissingLevels>0?"missingKey":"missingValue"):current==null?null:Display(current);
                return new Dictionary<string,object>{["path"]=@"HKCU\"+t.SubKey+@"\"+(string.IsNullOrEmpty(t.ValueName)?"(Default)":t.ValueName),["kind"]=t.ValueKind==Microsoft.Win32.RegistryValueKind.String?"REG_SZ":"REG_DWORD",
                    ["now"]=current==null?null:Display(current),["next"]=undo?before:current==null?null:PreviewValue(t,current),["before"]=before};
            }).ToArray();
        };
    }
    string Policy(RegistryTarget target,bool machine){
        try{
            var s=RegistryIO.Read(target,machine);
            if(s.NativeType==null)return s.KeyExists?"missingValue":"missingKey";
            if(s.NativeType!=4)return "invalid";
            return s.RawBase64 switch {"AQAAAA=="=>"1","AAAAAA=="=>"0",_=>"invalid"};
        }catch(UnauthorizedAccessException){return "denied";}
        catch{return "unavailable";}
    }
    internal Inspection[] Inspect(WindowsBuild os){
        var log=Operations();
        var legacy=Dates();
        return TweakCatalog.All.Select(d=>{
            var id=d.Id;
            if(d.Scope==TweakScope.ReadOnlyDiagnostic)
                return new Inspection(id,Reason:d.HintKey,UserPolicy:Policy(d.Targets[0],false),MachinePolicy:Policy(d.Targets[0],true));
            var saved=log.TryGetValue(id,out var op)||legacy.ContainsKey(id);
            try{
                var now=Capture(d);
                var reason=!d.Compatible(os.Build)?"Unsupported build":legacy.ContainsKey(LegacyId(id))?"Legacy history":
                    d.Targets.Any(Managed)?"Managed policy":null;
                if(op==null){
                    bool on=d.Targets.Select((t,i)=>Snapshot.Target(t,now[i])).SequenceEqual(now);
                    return new Inspection(id,on,saved,saved&&Status(Catalog.Single(t=>t.Id==id)).Conflict,reason){Values=now};
                }
                var e=op.Entries;
                bool desired=now.SequenceEqual(e.Select(x=>x.DesiredState));
                bool conflict=Conflicts(op,now);
                return new Inspection(id,desired,true,conflict,reason,now.SequenceEqual(e.Select(x=>x.Before)),
                    now.SequenceEqual(e.Select(x=>x.After??x.Before)),desired,os!=op.OsBuild,op.Stage){Values=now};
            }catch(UnauthorizedAccessException){return new Inspection(id,false,saved,saved,"Access denied");}
            catch{return new Inspection(id,false,saved,saved,"Unavailable");}
        }).ToArray();
    }
}
