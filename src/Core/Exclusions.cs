using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Threading;


namespace CleanupStudio {
    internal enum ExclusionKind {Invalid,File,Directory,Mask}
    internal enum ExclusionStorageState { Ready, Recovery }
    internal sealed class ExclusionRule {
        public string Path {get;set;}
        public ExclusionKind Kind {get;set;}
        public override string ToString() {
            return (Kind==ExclusionKind.Directory?"Папка":Kind==ExclusionKind.Mask?"Маска":"Файл")+"   "+Path;
        }
    }
    internal sealed partial class Exclusions {
        readonly string file,folder,profile,local;
        string revision="missing";
        static readonly LegacyJson Json=new LegacyJson {MaxJsonLength=131072};
        const int MaxBytes=131072;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        internal string RecoveryError {get;private set;}
        internal string RecoveryToken {get;private set;}
        internal ExclusionStorageState State {get{return current.Unavailable?ExclusionStorageState.Recovery:ExclusionStorageState.Ready;}}
        internal string RecoveryBackup {get;private set;}
        internal sealed class CompiledRules {
            public ExclusionRule[] Rules;
            public bool Unavailable;
            public HashSet<string> Exact, Prefixes;
            public Dictionary<string,List<Regex>> Patterns;
            internal bool Matches(string path) {
                if(Unavailable)return true;
                if(String.IsNullOrEmpty(path))return false;
                path=FileGuard.StripExtendedPrefix(path);
                if(Exact.Contains(path))return true;
                for(int slash=path.LastIndexOf('\\');slash>=0;slash=path.LastIndexOf('\\',slash-1)) {
                    var prefix=path.Substring(0,slash+1);
                    if(Prefixes.Contains(prefix))return true;
                    List<Regex> candidates;
                    if(Patterns.TryGetValue(prefix,out candidates)) {
                        foreach(var regex in candidates) {
                            try {if(regex.IsMatch(path))return true;}
                            catch(RegexMatchTimeoutException){return true;}
                        }
                    }
                    if(slash==0)break;
                }
                List<Regex> terminal;
                if(Patterns.TryGetValue(path+"\\",out terminal))
                    foreach(var regex in terminal) {
                        try {if(regex.IsMatch(path))return true;}catch(RegexMatchTimeoutException){return true;}
                    }
                return false;
            }
        }
        volatile CompiledRules current;
        internal Exclusions(string local,string userProfile) {
            this.local=local;
            profile=Path.GetFullPath(userProfile).TrimEnd('\\')+"\\";
            folder=AppSettings.AppDataDirectory(local);
            file=Path.Combine(folder,"exclusions.json");
            current=Build([]);
            try {
                using(FileGuard.LockSettings(folder)) {
                if(!Exists(folder))return;
                byte[] bytes;
                using(FileGuard.HoldDirectory(folder)) {
                FileGuard.ValidateSettingsDirectory(folder);
                if(!ValidateStorage())return;
                revision=null;
                using(var verified=FileGuard.OpenRegularRead(file))
                using(var stream=verified.Stream) {
                    FileGuard.ValidateSettingsFile(verified);
                    if(stream.Length>MaxBytes)throw new IOException("Список исключений слишком велик.");
                    bytes=new byte[stream.Length];
                    int offset=0;
                    while(offset<bytes.Length) {
                        int read=stream.Read(bytes,offset,bytes.Length-offset);
                        if(read==0)throw new IOException("Файл исключений изменился при чтении.");
                        offset+=read;
                    }
                }
                }
                revision=Digest(bytes);
                string body=Utf8.GetString(bytes).TrimStart('\uFEFF').Trim();
                if(!body.StartsWith('[') || !body.EndsWith(']'))
                    throw new FormatException("Ожидался массив правил.");
                var entries=Json.Deserialize<object[]>(body);
                current=Build(entries.Select(entry=>{
                    var legacy=entry as string;
                    if(legacy!=null)return InferRule(legacy);
                    var record=entry as Dictionary<string,object>;
                    object kind,path;
                    ExclusionKind type;
                    if(record==null || !record.TryGetValue("Kind",out kind) || !record.TryGetValue("Path",out path) ||
                        !Enum.TryParse(kind as string,out type) || type.ToString()!=(kind as string) || !(path is string))
                        throw new FormatException("Неверная запись исключения.");
                    return new ExclusionRule{Kind=type,Path=(string)path};
                }));
                }
            } catch(Exception error) {
                if(!(error is IOException || error is ArgumentException || error is InvalidOperationException || error is FormatException ||
                    error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception))throw;
                RecoveryError=error.Message;
                if(revision=="missing")revision=null;
                RecoveryToken=ComputeRecoveryToken(error);
                current.Unavailable=true;
            }
        }
        internal string Profile {get{return profile;}}
        internal string[] Rules {get{return current.Rules.Select(x=>x.Path).ToArray();}}
        internal ExclusionRule[] TypedRules {get{return current.Rules.Select(x=>new ExclusionRule{Kind=x.Kind,Path=x.Path}).ToArray();}}
        internal CompiledRules Snapshot() {return current;}
        internal bool Matches(string path) {return current.Matches(path);}
        internal Exclusions Fresh() {return new Exclusions(local,profile);}
        // Immutable rules snapshot for one long operation. The settings mutex
        // is taken only for a cheap revision check: the on-disk digest is
        // compared with the cached revision and a full reload (ACL checks,
        // JSON parse) happens only when the revision actually changed.
        // No lock is held while the caller's apply step runs.
        // The snapshot is frozen for the whole operation: external edits made
        // during the operation take effect only from the next operation. A
        // Recovery snapshot refuses deletions fail-closed in Execute.
        internal CompiledRules CaptureSnapshot() {
            using(FileGuard.LockSettings(folder)) {
                string diskRevision=null;bool diskRead=true;
                try {diskRevision=DiskRevision();}
                catch(Exception error) {
                    if(!(error is IOException || error is ArgumentException || error is InvalidOperationException ||
                        error is FormatException || error is UnauthorizedAccessException ||
                        error is System.ComponentModel.Win32Exception))throw;
                    diskRead=false;
                }
                if(!diskRead || diskRevision!=revision)Adopt(Fresh());
                return current;
            }
        }
        void Adopt(Exclusions fresh) {
            current=fresh.current;revision=fresh.revision;
            RecoveryError=fresh.RecoveryError;RecoveryToken=fresh.RecoveryToken;RecoveryBackup=fresh.RecoveryBackup;
        }
        string ComputeRecoveryToken(Exception error) {
            string fingerprint="missing";
            try {
                FileAttributes attributes;
                if(ReadAttributes(file,out attributes)) {
                    fingerprint=((uint)attributes).ToString("X8",System.Globalization.CultureInfo.InvariantCulture);
                    if(((uint)attributes&0x441410)==0) {
                        var info=new FileInfo(file);
                        fingerprint+="|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks;
                    }
                }
            } catch { fingerprint="unreadable"; }
            return "recovery:"+Digest(Utf8.GetBytes(error.GetType().FullName+"|"+error.Message+"|"+fingerprint));
        }
        string DiskRevision() {
            if(!Exists(folder))return "missing";
            FileGuard.ValidateSettingsDirectory(folder);
            if(!Exists(file))return "missing";
            using(var verified=FileGuard.OpenRegularRead(file))
            using(var stream=verified.Stream) {
                FileGuard.ValidateSettingsFile(verified);
                if(stream.Length>MaxBytes)return "oversized:"+stream.Length;
                var bytes=new byte[stream.Length];
                int offset=0;
                while(offset<bytes.Length) {
                    int read=stream.Read(bytes,offset,bytes.Length-offset);
                    if(read==0)throw new IOException("Файл исключений изменился при чтении.");
                    offset+=read;
                }
                return Digest(bytes);
            }
        }
        internal bool Execute(string path,Func<CompiledRules,bool> apply,out string refusal) {
            var snapshot=CaptureSnapshot();
            if(State==ExclusionStorageState.Recovery) {
                refusal="Исключения недоступны: "+RecoveryError;
                return false;
            }
            if(snapshot.Matches(path)) {refusal="Объект добавлен в исключения.";return false;}
            refusal=null;
            return apply(snapshot);
        }
        T UnderLock<T>(Func<bool,T> action) {
            using(FileGuard.LockSettings(folder))return action(true);
        }
        static string Digest(byte[] bytes) {
            return Convert.ToBase64String(SHA256.HashData(bytes)).Replace('/','_').Replace('+','-');
        }
        internal void Validate(string input) {CompilePattern(input);}
        static readonly System.Buffers.SearchValues<char> BadPathChars=System.Buffers.SearchValues.Create(":/\"<>|");
        static readonly System.Buffers.SearchValues<char> MaskChars=System.Buffers.SearchValues.Create("*?");
        ExclusionRule InferRule(string value) {
            var text=(value??"").Trim();
            var kind=IsMask(text)?ExclusionKind.Mask:text.EndsWith('\\') || Directory.Exists(text)?
                ExclusionKind.Directory:ExclusionKind.File;
            return new ExclusionRule{Path=text,Kind=kind};
        }
        internal ExclusionRule CreateRule(string input,ExclusionKind kind) {
            var text=input.Trim();
            CompilePattern(text);
            if(!Enum.IsDefined(kind) || kind==ExclusionKind.Invalid ||
                IsMask(text)!=(kind==ExclusionKind.Mask) ||
                (kind==ExclusionKind.File && text.EndsWith('\\')))
                throw new ArgumentException("Выберите тип правила, соответствующий пути.");
            return new ExclusionRule{Kind=kind,Path=kind==ExclusionKind.Directory?text.TrimEnd('\\'):text};
        }
        Regex CompilePattern(string input) {
            if(String.IsNullOrWhiteSpace(input) || input.Length>512 || !input.StartsWith(profile,StringComparison.OrdinalIgnoreCase) ||
                input.AsSpan(2).ContainsAny(BadPathChars) || input.Any(Char.IsControl) ||
                input.Contains(@"\\",StringComparison.Ordinal))
                throw new ArgumentException("Введите полный путь или маску внутри своего профиля.");
            string tail=input.Substring(profile.Length);
            if(tail.EndsWith('\\'))tail=tail.Substring(0,tail.Length-1);
            if(tail.Length==0 || tail.Split('\\').Any(part=>part.Length==0 || part=="." || part==".." || part.TrimEnd(' ','.')!=part))
                throw new ArgumentException("Введите полный путь или маску внутри своего профиля.");
            bool folderMask=IsMask(input) && input.EndsWith('\\');
            string patternSource=folderMask?input.TrimEnd('\\'):input;
            string escaped=Regex.Escape(patternSource);
            escaped=Regex.Replace(escaped,@"(?:\\\*)+",@"[^\\]*");
            escaped=escaped.Replace(@"\?",@"[^\\]");
            string suffix=folderMask?@"(?:\\.*)?\z":@"\z";
            return new Regex(@"\A"+escaped+suffix,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        }
        CompiledRules Build(IEnumerable<ExclusionRule> items) {
            var rules=new List<ExclusionRule>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextExact=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextPrefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextPatterns=new Dictionary<string,List<Regex>>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in items) {
                if(rules.Count==2000)throw new ArgumentException("Допустимо до 2000 исключений.");
                var rule=CreateRule(item.Path,item.Kind);
                if(!seen.Add(rule.Kind+"|"+rule.Path))continue;
                rules.Add(rule);
                if(rule.Kind==ExclusionKind.Mask) {
                    var path=rule.Path;
                    int cut=path.LastIndexOf('\\',path.AsSpan().IndexOfAny(MaskChars));
                    var key=path.Substring(0,cut+1);
                    List<Regex> bucket;
                    if(!nextPatterns.TryGetValue(key,out bucket))nextPatterns.Add(key,bucket=new List<Regex>());
                    bucket.Add(CompilePattern(path));
                } else {
                    nextExact.Add(rule.Path);
                    if(rule.Kind==ExclusionKind.Directory) {
                        nextExact.Add(rule.Path+"\\");
                        nextPrefixes.Add(rule.Path+"\\");
                    }
                }
            }
            return new CompiledRules {Rules=rules.ToArray(),Exact=nextExact,Prefixes=nextPrefixes,Patterns=nextPatterns};
        }
        internal void Save(IEnumerable<string> input) {SaveRules(input.Select(InferRule));}
        internal void SaveRules(IEnumerable<ExclusionRule> input,string expectedRecoveryToken=null) {
            UnderLock(acquired=>{
                if(!acquired)throw new IOException("Хранилище исключений занято. Повторите сохранение.");
                var latest=Fresh();
                bool revisionMatch=revision!=null && latest.revision==revision;
                bool recoveryMatch=revision==null && State==ExclusionStorageState.Recovery &&
                    latest.State==ExclusionStorageState.Recovery &&
                    !String.IsNullOrEmpty(RecoveryToken) &&
                    latest.RecoveryToken==RecoveryToken &&
                    (expectedRecoveryToken==null || expectedRecoveryToken==RecoveryToken);
                if(!revisionMatch && !recoveryMatch)
                    throw new IOException("Правила изменились или недоступны. Откройте редактор заново.");
                SaveCurrentRules(input,recoveryMatch);
                return true;
            });
        }
        void SaveCurrentRules(IEnumerable<ExclusionRule> input,bool forceRecover=false) {
            var compiled=Build(input);
            var data=Utf8.GetBytes(LegacyJson.Serialize(compiled.Rules.Select(r=>new Dictionary<string,string>{["Path"]=r.Path,["Kind"]=r.Kind.ToString()}).ToArray()));
            if(data.Length>MaxBytes)throw new IOException("Список исключений превышает 128 КиБ UTF-8.");
            var parent=Path.GetDirectoryName(folder);
            using(FileGuard.HoldDirectory(parent)) {
                FileGuard.CreateSettingsDirectory(folder);
                using(FileGuard.HoldDirectory(folder)) {
                    FileGuard.ValidateSettingsDirectory(folder);
                    bool hasOldFile=false;
                    bool removedUnsafe=false;
                    FileAttributes existingAttributes;
                    if(forceRecover && ReadAttributes(file,out existingAttributes) && ((uint)existingAttributes&0x441410)!=0 &&
                        (existingAttributes&FileAttributes.Directory)==0) {
                        File.Delete(file);
                        removedUnsafe=true;
                    } else {
                        hasOldFile=ValidateStorage();
                    }
                    string suffix=Guid.NewGuid().ToString("N");
                    string temp=Path.Combine(folder,suffix+".tmp");
                    string backup=(RecoveryError==null || removedUnsafe)?null:Path.Combine(folder,"exclusions.corrupt-"+suffix+".json");
                    try {
                        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                            stream.Write(data,0,data.Length);
                            stream.Flush(true);
                        }
                        using(var old=hasOldFile?FileGuard.OpenRegularRead(file,true):null) {
                            if(backup!=null && old!=null) {
                                old.Stream.Position=0;
                                using(var copy=new FileStream(FileGuard.NativePath(backup),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                                    old.Stream.CopyTo(copy);
                                    copy.Flush(true);
                                }
                            }
                            FileGuard.PublishSettingsFile(temp,file,old,validateExistingAcl:!forceRecover);
                        }
                    } finally {if(File.Exists(temp))File.Delete(temp);}
                    RecoveryBackup=backup!=null && File.Exists(backup)?backup:null;
                }
            }
            current=compiled;
            revision=Digest(data);
            RecoveryError=null;
            RecoveryToken=null;
        }
        bool ValidateStorage() {
            if(!FastScanner.SafeDirectory(folder))throw new IOException("Папка исключений недоступна.");
            FileAttributes attributes;
            if(!ReadAttributes(file,out attributes))return false;
            if(((uint)attributes&0x441410)!=0)
                throw new IOException("Файл исключений недоступен.");
            return true;
        }
        static bool Exists(string path) {
            FileAttributes attributes;
            return ReadAttributes(path,out attributes);
        }
        static bool ReadAttributes(string path,out FileAttributes attributes) {
            attributes=0;
            try {attributes=File.GetAttributes(path);return true;}
            catch(FileNotFoundException) {return false;}
            catch(DirectoryNotFoundException) {return false;}
        }
        static bool IsMask(string value) {return value.AsSpan().ContainsAny(MaskChars);}
    }
}
