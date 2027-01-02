using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio;

internal sealed record GgufInfo(
    string Architecture,
    string Quant,
    string ParamLabel,
    int ContextLength,
    int BlockCount,
    int HeadCount,
    int HeadCountKv,
    int HeadDim,
    long KvBytesPer1kFp16);

internal static class GgufHeader {
    const uint Magic = 0x46554747u; // "GGUF" little-endian
    const int MaxKvCount = 1024;
    const int MaxReadBytes = 512 * 1024;
    const int MaxStringLen = 4096;
    internal const int HeaderSize = 24;

    internal static GgufInfo TryRead(string path,FileGuard.DirectoryLease pinnedParent) {
        if(string.IsNullOrWhiteSpace(path))return null;
        try {
            if(pinnedParent!=null && FileGuard.TryOpenRegularReadHandle(path,true,pinnedParent,out var handle,out long length)) {
                using(handle) return TryParseHandle(handle,length);
            }
            using var file = FileGuard.OpenRegularRead(path,allowHardLinks:true,pinnedParent:pinnedParent);
            return TryParse(file.Stream);
        } catch {
            return null;
        }
    }

    internal static GgufInfo TryParseHandle(SafeFileHandle handle,long length) {
        if(handle==null || handle.IsInvalid || length<HeaderSize)return null;
        Span<byte> header = stackalloc byte[HeaderSize];
        int got = 0;
        while(got<HeaderSize) {
            int n = RandomAccess.Read(handle,header.Slice(got),got);
            if(n<=0)return null;
            got+=n;
        }
        if(!HasSupportedHeader(header))return null;
        int toRead = (int)Math.Min(length,MaxReadBytes);
        if(toRead<=HeaderSize)return null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(toRead);
        try {
            header.CopyTo(buffer);
            int filled = HeaderSize;
            while(filled<toRead) {
                int n = RandomAccess.Read(handle,buffer.AsSpan(filled,toRead-filled),filled);
                if(n<=0)break;
                filled+=n;
            }
            return TryParse(buffer.AsSpan(0,filled));
        } finally {ArrayPool<byte>.Shared.Return(buffer);}
    }

    internal static GgufInfo TryParse(Stream stream) {
        if(stream==null || !stream.CanRead || stream.Length<HeaderSize)return null;
        Span<byte> header = stackalloc byte[HeaderSize];
        if(stream.ReadAtLeast(header,HeaderSize,false)!=HeaderSize ||
           !HasSupportedHeader(header))return null;
        int toRead = (int)Math.Min(stream.Length,MaxReadBytes);
        if(toRead<=HeaderSize)return null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(toRead);
        try {
            header.CopyTo(buffer);
            int filled=HeaderSize+stream.ReadAtLeast(buffer.AsSpan(HeaderSize,toRead-HeaderSize),
                toRead-HeaderSize,false);
            return TryParse(buffer.AsSpan(0,filled));
        } finally {ArrayPool<byte>.Shared.Return(buffer);}
    }

    internal static GgufInfo TryParse(ReadOnlySpan<byte> data) {
        if(data.Length<HeaderSize || !HasSupportedHeader(data))return null;
        ulong kvCountRaw = BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
        int pos = HeaderSize;
        int kvCount = (int)Math.Min(kvCountRaw,(ulong)MaxKvCount);

        string arch = null, paramLabel = null;
        int? fileType = null;
        int ctx = 0, blocks = 0, heads = 0, headsKv = 0, embed = 0, keyLen = 0;

        for(int i=0;i<kvCount && pos<data.Length;i++) {
            if(!TryReadString(data,ref pos,out string key))break;
            if(pos+4>data.Length)break;
            uint vtype = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos,4));
            pos+=4;

            if(key=="general.architecture" && vtype==8) {
                if(!TryReadString(data,ref pos,out arch))break;
            } else if(key=="general.size_label" && vtype==8) {
                if(!TryReadString(data,ref pos,out paramLabel))break;
            } else if(key=="general.file_type" && TryReadInt(data,ref pos,vtype,out int ft)) {
                fileType = ft;
            } else if(MatchArchKey(key,arch,"context_length") && TryReadInt(data,ref pos,vtype,out int c)) {
                if(c>0)ctx = c;
            } else if(MatchArchKey(key,arch,"block_count") && TryReadInt(data,ref pos,vtype,out int b)) {
                if(b>0)blocks = b;
            } else if(MatchArchKey(key,arch,"attention.head_count") && TryReadInt(data,ref pos,vtype,out int h)) {
                if(h>0)heads = h;
            } else if(MatchArchKey(key,arch,"attention.head_count_kv") && TryReadInt(data,ref pos,vtype,out int hkv)) {
                if(hkv>0)headsKv = hkv;
            } else if(MatchArchKey(key,arch,"embedding_length") && TryReadInt(data,ref pos,vtype,out int emb)) {
                if(emb>0)embed = emb;
            } else if(MatchArchKey(key,arch,"attention.key_length") && TryReadInt(data,ref pos,vtype,out int kl)) {
                if(kl>0)keyLen = kl;
            } else {
                if(!SkipValue(data,ref pos,vtype,0))break;
            }
        }

        string quant = fileType.HasValue ? MapFileType(fileType.Value) : "";
        if(string.IsNullOrEmpty(arch) && string.IsNullOrEmpty(quant) && ctx==0 && blocks==0)return null;

        int effHeadsKv = headsKv>0 ? headsKv : heads;
        int effHeadDim = keyLen>0 ? keyLen : (embed>0 && heads>0 ? embed/heads : 0);
        long kvPer1kFp16 = 0;
        if(blocks>0 && effHeadsKv>0 && effHeadDim>0) {
            // 2 (K+V) * layers * kv_heads * head_dim * 1024 tokens * 2 bytes (FP16)
            long layerHeads = (long)blocks * effHeadsKv;
            long bytesPerHead = effHeadDim * 4096L;
            kvPer1kFp16 = layerHeads>long.MaxValue/bytesPerHead ? long.MaxValue : layerHeads*bytesPerHead;
        }

        return new GgufInfo(
            arch??"",
            quant,
            paramLabel??"",
            ctx,
            blocks,
            heads,
            effHeadsKv,
            effHeadDim,
            kvPer1kFp16);
    }

    static bool HasSupportedHeader(ReadOnlySpan<byte> header) =>
        BinaryPrimitives.ReadUInt32LittleEndian(header)==Magic &&
        BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) is 2 or 3;

    static bool MatchArchKey(string key,string arch,string suffix) {
        if(!key.EndsWith(suffix,StringComparison.Ordinal))return false;
        int dot = key.Length - suffix.Length - 1;
        if(dot<=0 || key[dot]!='.')return false;
        if(string.IsNullOrEmpty(arch))return !key.StartsWith("general.",StringComparison.Ordinal) && !key.StartsWith("tokenizer.",StringComparison.Ordinal);
        return dot==arch.Length && key.AsSpan(0,dot).SequenceEqual(arch);
    }

    static bool TryReadString(ReadOnlySpan<byte> data,ref int pos,out string value) {
        value = null;
        if(pos+8>data.Length)return false;
        ulong len = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos,8));
        pos+=8;
        if(len>(ulong)(data.Length-pos))return false;
        if(len>MaxStringLen) {
            pos+=(int)len;
            value = "";
            return true;
        }
        value = Encoding.UTF8.GetString(data.Slice(pos,(int)len));
        pos+=(int)len;
        return true;
    }

    static bool TryReadInt(ReadOnlySpan<byte> data,ref int pos,uint vtype,out int value) {
        value = 0;
        switch(vtype) {
            case 0: // UINT8
                if(pos+1>data.Length)return false;
                value = data[pos++]; return true;
            case 1: // INT8
                if(pos+1>data.Length)return false;
                value = (sbyte)data[pos++]; return true;
            case 2: // UINT16
                if(pos+2>data.Length)return false;
                value = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos,2)); pos+=2; return true;
            case 3: // INT16
                if(pos+2>data.Length)return false;
                value = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(pos,2)); pos+=2; return true;
            case 4: // UINT32
                if(pos+4>data.Length)return false;
                uint u32 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos,4)); pos+=4;
                value = u32>int.MaxValue ? int.MaxValue : (int)u32; return true;
            case 5: // INT32
                if(pos+4>data.Length)return false;
                value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos,4)); pos+=4; return true;
            case 10: // UINT64
                if(pos+8>data.Length)return false;
                ulong u64 = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos,8)); pos+=8;
                value = u64>int.MaxValue ? int.MaxValue : (int)u64; return true;
            case 11: // INT64
                if(pos+8>data.Length)return false;
                long i64 = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(pos,8)); pos+=8;
                value = (int)Math.Clamp(i64,int.MinValue,int.MaxValue); return true;
            default:
                return false;
        }
    }

    static int ScalarSize(uint vtype)=>vtype switch {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => -1
    };

    static bool SkipValue(ReadOnlySpan<byte> data,ref int pos,uint vtype,int depth) {
        if(depth>4)return false;
        int scalar = ScalarSize(vtype);
        if(scalar>0) {
            if(pos+scalar>data.Length)return false;
            pos+=scalar;
            return true;
        }
        if(vtype==8) { // STRING
            if(pos+8>data.Length)return false;
            ulong len = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos,8));
            pos+=8;
            if(len>(ulong)(data.Length-pos))return false;
            pos+=(int)len;
            return true;
        }
        if(vtype==9) { // ARRAY
            if(pos+12>data.Length)return false;
            uint elemType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos,4));
            ulong count = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos+4,8));
            pos+=12;
            int elemScalar = ScalarSize(elemType);
            if(elemScalar>0) {
                if(count>(ulong)((data.Length-pos)/elemScalar))return false;
                pos+=(int)(count*(ulong)elemScalar);
                return true;
            }
            // String or nested arrays (e.g. tokenizer.ggml.tokens) can be huge; stop cleanly if beyond buffer
            if(count>200000)return false;
            for(ulong i=0;i<count;i++) {
                if(!SkipValue(data,ref pos,elemType,depth+1))return false;
            }
            return true;
        }
        return false;
    }

    internal static string MapFileType(int ft)=>ft switch {
        0=>"F32", 1=>"F16", 2=>"Q4_0", 3=>"Q4_1", 7=>"Q8_0", 8=>"Q5_0", 9=>"Q5_1",
        10=>"Q2_K", 11=>"Q3_K_S", 12=>"Q3_K_M", 13=>"Q3_K_L",
        14=>"Q4_K_S", 15=>"Q4_K_M", 16=>"Q5_K_S", 17=>"Q5_K_M", 18=>"Q6_K",
        19=>"IQ2_XXS", 20=>"IQ2_XS", 21=>"Q2_K_S", 22=>"IQ3_XS", 23=>"IQ3_XXS",
        24=>"IQ1_S", 25=>"IQ4_NL", 26=>"IQ3_S", 27=>"IQ3_M", 28=>"IQ2_S",
        29=>"IQ2_M", 30=>"IQ4_XS", 31=>"IQ1_M", 32=>"BF16",
        36=>"TQ1_0", 37=>"TQ2_0",
        _=>""
    };
}
