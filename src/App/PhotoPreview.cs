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
