using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace CleanupStudio;

internal static class ShellTargetSignatures {
    internal readonly record struct Result(string Status,string Publisher);
    internal sealed class SessionCache {
        readonly Dictionary<string,(long Length,DateTime Written,Result Result)> entries=new(StringComparer.OrdinalIgnoreCase);
        internal Result Get(string path,long length,DateTime written,Func<Result> read){
            lock(entries){
                if(entries.TryGetValue(path,out var saved)&&saved.Length==length&&saved.Written==written)return saved.Result;
                var result=read();
                if(entries.Count>=256)entries.Clear();
                entries[path]=(length,written,result);
                return result;
            }
        }
    }
    static readonly SessionCache Cache=new();

    internal static Result Inspect(string path,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!FileGuard.IsAbsoluteDrivePath(path)||!LeftoverScanner.IsFixedReadyDrive(path))return new("Unknown",null);
        try{
            using var file=FileGuard.OpenRegularRead(path,allowHardLinks:true);
            string native=FileGuard.NativePath(path);
            return Cache.Get(path,file.Stream.Length,File.GetLastWriteTimeUtc(native),()=>{
                token.ThrowIfCancellationRequested();
                string status=AuthenticodeVerifier.VerifyOffline(path,out bool embeddedVerified,out string catalogPublisher);
                token.ThrowIfCancellationRequested();
                if(status!="signed")return new(status=="unsigned"?"Unsigned":"Unknown",null);
                if(!embeddedVerified)return new("Signed",catalogPublisher??L.T("Windows catalog signature (publisher unavailable offline)"));
                string publisher=null;
                try{
                    // CertificateLoader accepts certificate files, not signed PE containers.
#pragma warning disable SYSLIB0057
                    using var cert=X509Certificate.CreateFromSignedFile(native);
#pragma warning restore SYSLIB0057
                    publisher=SupportDiagnostics.DisplayLine(cert.Subject);
                }catch(CryptographicException){ /* Verification can succeed even when the certificate subject is unavailable. */ }
                return new("Signed",publisher);
            });
        }catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException or Win32Exception {NativeErrorCode:2 or 3}){
            return new("Missing",null);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException){
            return new("Unknown",null);
        }
    }
}
