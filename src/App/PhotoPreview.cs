using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CleanupStudio;

internal static class PhotoPreview {
    internal sealed record Thumb(int width,int height,string pixels);
    const int Limit=32*1024*1024;

    internal static Thumb Load(ScanEntry entry,bool privacy){
        if(privacy||entry.Length is <24 or >Limit)return null;
        try {
            var ext=Path.GetExtension(entry.Path).ToLowerInvariant();
            if(ext is not (".png" or ".jpg" or ".jpeg")||ProtectedPaths.IsInProtectedVirtualDiskRoot(entry.Path))return null;
            using var file=FileGuard.OpenVerifiedRead(entry,false);
            var bytes=new byte[(int)entry.Length];
            file.Stream.ReadExactly(bytes);
            if(!Header(bytes,ext==".png"))return null;
            using var stream=new MemoryStream(bytes,false);
            using var image=Image.FromStream(stream,false,true);
            double scale=Math.Min(1,240d/Math.Max(image.Width,image.Height));
            int w=Math.Max(1,(int)(image.Width*scale)),h=Math.Max(1,(int)(image.Height*scale));
            using var bitmap=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(bitmap))g.DrawImage(image,0,0,w,h);
            var rgba=new byte[w*h*4];
            var data=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,bitmap.PixelFormat);
            try {Marshal.Copy(data.Scan0,rgba,0,rgba.Length);}
            finally {bitmap.UnlockBits(data);}
            for(int i=0;i<rgba.Length;i+=4)(rgba[i],rgba[i+2])=(rgba[i+2],rgba[i]);
            return new(w,h,Convert.ToBase64String(rgba));
        } catch(Exception){return null;}
    }

    internal static string TryReadDimensions(ScanEntry entry){
        if(entry==null||entry.Length<24||entry.CloudOnly||ProtectedPaths.IsInProtectedVirtualDiskRoot(entry.Path))return null;
        string ext=Path.GetExtension(entry.Path).ToLowerInvariant();
        if(ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp"))return null;
        try{
            using var file=FileGuard.OpenVerifiedRead(entry,false);
            int toRead=(int)Math.Min(65536,entry.Length);
            byte[] buf=new byte[toRead];
            int read=0;
            while(read<toRead){
                int n=file.Stream.Read(buf,read,toRead-read);
                if(n<=0)break;
                read+=n;
            }
            return TryParseDimensions(buf.AsSpan(0,read),ext);
        }catch{return null;}
    }

    internal static string TryParseDimensions(ReadOnlySpan<byte> b,string ext){
        static string Format(uint w,uint h)=>w is >0 and <=65535&&h is >0 and <=65535?$"{w}×{h}":null;
        if(ext==".png"&&b.Length>=24&&BinaryPrimitives.ReadUInt64BigEndian(b)==0x89504E470D0A1A0AUL&&b[12..16].SequenceEqual("IHDR"u8))
            return Format(BinaryPrimitives.ReadUInt32BigEndian(b[16..]),BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
        if(ext==".gif"&&b.Length>=10&&(b[..6].SequenceEqual("GIF89a"u8)||b[..6].SequenceEqual("GIF87a"u8)))
            return Format(BinaryPrimitives.ReadUInt16LittleEndian(b[6..]),BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
        if(ext==".bmp"&&b.Length>=26&&b[0]=='B'&&b[1]=='M'){
            int w=BinaryPrimitives.ReadInt32LittleEndian(b[18..]);
            long h=Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(b[22..]));
            return w>0&&h>0&&h<=65535?Format((uint)w,(uint)h):null;
        }
        if(ext==".webp"&&b.Length>=30&&b[..4].SequenceEqual("RIFF"u8)&&b[8..12].SequenceEqual("WEBP"u8)){
            if(b[12..16].SequenceEqual("VP8X"u8)&&b.Length>=30){
                uint w=(uint)(b[24]|(b[25]<<8)|(b[26]<<16))+1;
                uint h=(uint)(b[27]|(b[28]<<8)|(b[29]<<16))+1;
                return Format(w,h);
            }
            if(b[12..16].SequenceEqual("VP8 "u8)&&b.Length>=30&&b[23]==0x9D&&b[24]==0x01&&b[25]==0x2A){
                uint w=(uint)(BinaryPrimitives.ReadUInt16LittleEndian(b[26..])&0x3FFF);
                uint h=(uint)(BinaryPrimitives.ReadUInt16LittleEndian(b[28..])&0x3FFF);
                return Format(w,h);
            }
            if(b[12..16].SequenceEqual("VP8L"u8)&&b.Length>=25&&b[20]==0x2F){
                uint bits=BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                return Format((bits&0x3FFF)+1,((bits>>14)&0x3FFF)+1);
            }
        }
        if(ext is ".jpg" or ".jpeg"&&b.Length>=12&&b[0]==0xFF&&b[1]==0xD8){
            int i=2;
            while(i+1<b.Length&&b[i++]==0xFF){
                while(i<b.Length&&b[i]==0xFF)i++;
                if(i>=b.Length)return null;
                byte marker=b[i++];
                if(marker is 0x00 or 0xD9 or 0xDA)return null;
                if(marker is 0x01 or (>=0xD0 and <=0xD7))continue;
                if(marker is 0xC0 or 0xC1 or 0xC2){
                    if(i+7>b.Length)return null;
                    int segLen=BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
                    if(segLen<8)return null;
                    return Format(BinaryPrimitives.ReadUInt16BigEndian(b[(i+5)..]),BinaryPrimitives.ReadUInt16BigEndian(b[(i+3)..]));
                }
                if(i+2>b.Length)return null;
                int n=BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
                if(n<2||i+n>b.Length)return null;
                i+=n;
            }
        }
        return null;
    }

    // Reject oversized rasters before allocating any native decoder surfaces.
    static bool Header(ReadOnlySpan<byte> b,bool png){
        static bool Fits(uint w,uint h)=>w is >0 and <=16384&&h is >0 and <=16384&&w*h<=24000000;
        if(png)return BinaryPrimitives.ReadUInt64BigEndian(b)==0x89504E470D0A1A0AUL&&
            b[12..16].SequenceEqual("IHDR"u8)&&BinaryPrimitives.ReadUInt64BigEndian(b[^8..])==0x49454E44AE426082UL&&
            Fits(BinaryPrimitives.ReadUInt32BigEndian(b[16..]),BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
        if(b[0]!=255||b[1]!=216||b[^2]!=255||b[^1]!=217)return false;
        int i=2;
        while(i+2<b.Length&&b[i++]==255){
            while(i<b.Length&&b[i]==255)i++;
            if(i>=b.Length)return false;
            byte marker=b[i++];
            if(marker is 0xc0 or 0xc1 or 0xc2)
                return i+7<=b.Length&&Fits(BinaryPrimitives.ReadUInt16BigEndian(b[(i+5)..]),BinaryPrimitives.ReadUInt16BigEndian(b[(i+3)..]));
            if(marker is not (>=0xe0 and <=0xef or 0xdb or 0xc4 or 0xfe or 0xdd)||i+2>b.Length)return false;
            int n=BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
            if(n<2||i+n>b.Length)return false;
            i+=n;
        }
        return false;
    }
}
