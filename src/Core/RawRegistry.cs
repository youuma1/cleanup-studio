using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio;
internal sealed record Snapshot(bool KeyExists,int? NativeType=null,string RawBase64=null){
    internal static Snapshot Target(RegistryTarget t,Snapshot before){
        if(before.NativeType!=null){
            if(!before.KeyExists||before.NativeType!=(int)t.ValueKind)throw new InvalidDataException();
            int size=Convert.FromBase64String(before.RawBase64).Length;
            if(t.ValueKind==RegistryValueKind.DWord?size!=4:size>65536||size%2!=0)throw new InvalidDataException();
        }else if(before.RawBase64!=null)throw new InvalidDataException();
        if(t.ClearMask==0)return new(true,(int)t.ValueKind,Convert.ToBase64String(t.TargetBytes.AsSpan()));
        if(before.NativeType!=1)throw new InvalidDataException();
        string flags=new UnicodeEncoding(false,false,true).GetString(Convert.FromBase64String(before.RawBase64));
        if(flags.EndsWith('\0'))flags=flags[..^1];
        if(flags.Length is 0 or >10||flags.AsSpan().IndexOfAnyExceptInRange('0','9')>=0||
            !uint.TryParse(flags,NumberStyles.None,CultureInfo.InvariantCulture,out var bits))throw new InvalidDataException();
        if((bits&t.ClearMask)==0)return before;
        var value=(bits&~(uint)t.ClearMask).ToString(CultureInfo.InvariantCulture);
        return new(true,1,Convert.ToBase64String(Encoding.Unicode.GetBytes(value+"\0")));
    }
}
internal sealed class RawRegistry(string prefix){
    const string Api="advapi32.dll";
    [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegOpenKeyExW(SafeRegistryHandle root,string path,int options,int rights,out SafeRegistryHandle key);
    [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegCreateKeyExW(SafeRegistryHandle root,string path,int reserved,string cls,int options,int rights,
        IntPtr security,out SafeRegistryHandle key,out int disposition);
    [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegQueryValueExW(SafeRegistryHandle key,string name,IntPtr reserved,out int kind,[Out] byte[] bytes,ref uint size);
    [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegSetValueExW(SafeRegistryHandle key,string name,int reserved,int kind,byte[] bytes,int size);
    [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegDeleteValueW(SafeRegistryHandle key,string name);
    static void Check(int rc){
        if(rc==5)throw new UnauthorizedAccessException();
        if(rc!=0)throw new IOException(new Win32Exception(rc).Message);
    }
    SafeRegistryHandle Open(string path,bool machine=false,int rights=1){
        int rc=RegOpenKeyExW((machine?Registry.LocalMachine:Registry.CurrentUser).Handle,prefix+path,0,rights,out var key);
        if(rc==2)return null;
        Check(rc);
        return key;
    }
    static Snapshot Query(SafeRegistryHandle key,string name){
        if(key==null)return new(false);
        byte[] bytes=null;
        for(int i=0;i<8;i++){
            uint size=(uint)(bytes?.Length??0);
            int rc=RegQueryValueExW(key,name,IntPtr.Zero,out int kind,bytes,ref size);
            if(rc==2)return new(true);
            if(rc!=234)Check(rc);
            if(size>65536)throw new InvalidDataException();
            if(rc==0&&bytes!=null&&size<=bytes.Length)return new(true,kind,Convert.ToBase64String(bytes,0,(int)size));
            bytes=new byte[Math.Max(size,1u)];
        }
        throw new IOException();
    }
    internal Snapshot Read(RegistryTarget t,bool machine=false){
        using var key=Open(t.SubKey,machine);
        return Query(key,t.ValueName);
    }
    internal static IEnumerable<string> Paths(string path){
        string current="";
        foreach(var part in path.Split('\\')){
            current=current==""?part:current+@"\"+part;
            yield return current;
        }
    }
    internal void Ensure(string path,Action<string> created){
        foreach(var part in Paths(path)){
            using var existing=Open(part);
            if(existing!=null)continue;
            Check(RegCreateKeyExW(Registry.CurrentUser.Handle,prefix+part,0,null,0,1,IntPtr.Zero,out var key,out int disposition));
            using(key)if(disposition==1)created(part);
        }
    }
    internal Snapshot Replace(RegistryTarget t,Snapshot expected,Snapshot next){
        using var key=Open(t.SubKey,false,3);
        if(key==null||Query(key,t.ValueName)!=expected)throw new InvalidOperationException();
        if(next.NativeType is int kind){
            var bytes=Convert.FromBase64String(next.RawBase64);
            // Some Win32 versions include an adjacent NUL for unterminated REG_SZ.
            // Keep a nonzero sentinel outside the exact byte count passed to the API.
            int length=bytes.Length;
            if(kind is 1 or 2 or 7)bytes=[..bytes,0xff,0xff];
            Check(RegSetValueExW(key,t.ValueName,0,kind,bytes,length));
        }else Check(RegDeleteValueW(key,t.ValueName));
        var actual=Query(key,t.ValueName);
        if(actual!=next with {KeyExists=true})throw new IOException();
        return actual;
    }
    internal bool RemoveEmpty(string path){
        using var key=Registry.CurrentUser.OpenSubKey(prefix+path);
        if(key==null)return true;
        if(key.ValueCount!=0||key.SubKeyCount!=0)return false;
        Registry.CurrentUser.DeleteSubKey(prefix+path,false);
        return true;
    }
}
