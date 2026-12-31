using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio;

internal static class AuthenticodeVerifier {
    static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    const uint WtdUiNone = 2;
    const uint WtdRevokeNone = 0;
    const uint WtdChoiceFile = 1;
    const uint WtdChoiceCatalog = 2;
    const uint WtdStateActionVerify = 1;
    const uint WtdStateActionClose = 2;
    const uint WtdRevocationCheckNone = 0x00000010;
    const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    const int TrustENoSignature = unchecked((int)0x800B0100);
    const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    const int TrustEProviderUnknown = unchecked((int)0x800B0004);

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustFileInfo {
        internal uint CbStruct;
        internal nint FilePath;
        internal nint FileHandle;
        internal nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustCatalogInfo {
        internal uint CbStruct;
        internal uint CatalogVersion;
        internal nint CatalogFilePath;
        internal nint MemberTag;
        internal nint MemberFilePath;
        internal nint MemberFileHandle;
        internal nint CalculatedFileHash;
        internal uint CalculatedFileHashSize;
        internal nint CatalogContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustData {
        internal uint CbStruct;
        internal nint PolicyCallbackData;
        internal nint SipClientData;
        internal uint UiChoice;
        internal uint RevocationChecks;
        internal uint UnionChoice;
        internal nint UnionPtr;
        internal uint StateAction;
        internal nint StateData;
        internal nint UrlReference;
        internal uint ProvFlags;
        internal uint UiContext;
        internal nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct CatalogInfo {
        internal uint CbStruct;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]
        internal string CatalogFile;
    }

    [DllImport("wintrust.dll",ExactSpelling=true,SetLastError=false)]
    static extern int WinVerifyTrust(nint hwnd,ref Guid pgActionID,ref WinTrustData pWVTData);

    [DllImport("wintrust.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CryptCATAdminAcquireContext2(out nint hCatAdmin,nint pgSubsystem,string pwszHashAlgorithm,nint pStrongHashPolicy,uint dwFlags);

    [DllImport("wintrust.dll",SetLastError=true)]
    static extern bool CryptCATAdminReleaseContext(nint hCatAdmin,uint dwFlags);

    [DllImport("wintrust.dll",SetLastError=true)]
    static extern bool CryptCATAdminCalcHashFromFileHandle2(nint hCatAdmin,SafeFileHandle hFile,ref uint pcbHash,byte[] pbHash,uint dwFlags);

    [DllImport("wintrust.dll",SetLastError=true)]
    static extern nint CryptCATAdminEnumCatalogFromHash(nint hCatAdmin,byte[] pbHash,uint cbHash,uint dwFlags,ref nint phPrevCatInfo);

    [DllImport("wintrust.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CryptCATCatalogInfoFromContext(nint hCatInfo,ref CatalogInfo psCatInfo,uint dwFlags);

    [DllImport("wintrust.dll",SetLastError=true)]
    static extern bool CryptCATAdminReleaseCatalogContext(nint hCatAdmin,nint hCatInfo,uint dwFlags);

    /// <summary>
    /// Verifies Authenticode signature (embedded or Windows Catalog) strictly offline.
    /// Returns "signed", "unsigned", "invalid", or "unchecked".
    /// </summary>
    internal static string VerifyOffline(string path)=>VerifyOffline(path,out _);

    internal static string VerifyOffline(string path,out bool embeddedVerified) {
        embeddedVerified=false;
        if(string.IsNullOrWhiteSpace(path))return "unchecked";
        string ext = Path.GetExtension(path);
        if(!ext.Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
           !ext.Equals(".dll",StringComparison.OrdinalIgnoreCase) &&
           !ext.Equals(".msi",StringComparison.OrdinalIgnoreCase) &&
           !ext.Equals(".ps1",StringComparison.OrdinalIgnoreCase) &&
           !ext.Equals(".scr",StringComparison.OrdinalIgnoreCase) &&
           !ext.Equals(".cpl",StringComparison.OrdinalIgnoreCase))
            return "unchecked";

        string target = path.Length>=248 && FileGuard.IsAbsoluteDrivePath(path) ? FileGuard.NativePath(path) : path;
        int embedded = VerifyEmbedded(target);
        if(embedded==0){embeddedVerified=true;return "signed";}
        if(embedded is TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown) {
            int cat = VerifyCatalog(target);
            if(cat==0)return "signed";
            if(cat==TrustENoSignature)return "unsigned";
            return "invalid";
        }
        return "invalid";
    }

    static int VerifyEmbedded(string target) {
        nint pathPtr = 0;
        nint fileInfoPtr = 0;
        Guid action = ActionGenericVerifyV2;
        var data = new WinTrustData();
        try {
            pathPtr = Marshal.StringToCoTaskMemUni(target);
            var fileInfo = new WinTrustFileInfo {
                CbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPtr
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo,fileInfoPtr,false);

            data = new WinTrustData {
                CbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceFile,
                UnionPtr = fileInfoPtr,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval
            };
            return WinVerifyTrust(0,ref action,ref data);
        } catch {
            return TrustENoSignature;
        } finally {
            if(data.StateData!=0) {
                data.StateAction = WtdStateActionClose;
                try { _ = WinVerifyTrust(0,ref action,ref data); } catch { /* ignore */ }
            }
            if(fileInfoPtr!=0)Marshal.FreeCoTaskMem(fileInfoPtr);
            if(pathPtr!=0)Marshal.FreeCoTaskMem(pathPtr);
        }
    }

    static int VerifyCatalog(string target) {
        nint catAdmin = 0;
        nint catInfoHandle = 0;
        nint catPathPtr = 0, tagPtr = 0, memberPathPtr = 0, catInfoStructPtr = 0;
        Guid action = ActionGenericVerifyV2;
        var data = new WinTrustData();
        try {
            if(!CryptCATAdminAcquireContext2(out catAdmin,0,"SHA256",0,0) || catAdmin==0)
                return TrustENoSignature;
            using var handle = File.OpenHandle(target,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
            uint hashSize = 0;
            _ = CryptCATAdminCalcHashFromFileHandle2(catAdmin,handle,ref hashSize,null,0);
            if(hashSize is 0 or >128)return TrustENoSignature;
            byte[] hash = new byte[hashSize];
            if(!CryptCATAdminCalcHashFromFileHandle2(catAdmin,handle,ref hashSize,hash,0))
                return TrustENoSignature;
            nint prev = 0;
            catInfoHandle = CryptCATAdminEnumCatalogFromHash(catAdmin,hash,hashSize,0,ref prev);
            if(catInfoHandle==0)return TrustENoSignature;

            var ci = new CatalogInfo { CbStruct = (uint)Marshal.SizeOf<CatalogInfo>() };
            if(!CryptCATCatalogInfoFromContext(catInfoHandle,ref ci,0) || string.IsNullOrEmpty(ci.CatalogFile))
                return TrustENoSignature;

            string tag = Convert.ToHexString(hash,0,(int)hashSize);
            catPathPtr = Marshal.StringToCoTaskMemUni(ci.CatalogFile);
            tagPtr = Marshal.StringToCoTaskMemUni(tag);
            memberPathPtr = Marshal.StringToCoTaskMemUni(target);
            var wtc = new WinTrustCatalogInfo {
                CbStruct = (uint)Marshal.SizeOf<WinTrustCatalogInfo>(),
                CatalogFilePath = catPathPtr,
                MemberTag = tagPtr,
                MemberFilePath = memberPathPtr,
                MemberFileHandle = handle.DangerousGetHandle()
            };
            catInfoStructPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustCatalogInfo>());
            Marshal.StructureToPtr(wtc,catInfoStructPtr,false);

            data = new WinTrustData {
                CbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceCatalog,
                UnionPtr = catInfoStructPtr,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval
            };
            return WinVerifyTrust(0,ref action,ref data);
        } catch {
            return TrustENoSignature;
        } finally {
            if(data.StateData!=0) {
                data.StateAction = WtdStateActionClose;
                try { _ = WinVerifyTrust(0,ref action,ref data); } catch { /* ignore */ }
            }
            if(catInfoStructPtr!=0)Marshal.FreeCoTaskMem(catInfoStructPtr);
            if(memberPathPtr!=0)Marshal.FreeCoTaskMem(memberPathPtr);
            if(tagPtr!=0)Marshal.FreeCoTaskMem(tagPtr);
            if(catPathPtr!=0)Marshal.FreeCoTaskMem(catPathPtr);
            if(catInfoHandle!=0 && catAdmin!=0)CryptCATAdminReleaseCatalogContext(catAdmin,catInfoHandle,0);
            if(catAdmin!=0)CryptCATAdminReleaseContext(catAdmin,0);
        }
    }
}
