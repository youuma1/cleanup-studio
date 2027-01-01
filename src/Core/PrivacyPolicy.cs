using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CleanupStudio;
internal static class PrivacyPolicy {
    static readonly byte[] RedactedUtf8="••••"u8.ToArray();
    static readonly HashSet<string> SensitiveFields=new(StringComparer.OrdinalIgnoreCase){
        "pixels","name","path","rootpath","errorpath","info","error","errordetails","detail","details",
        "drivername","item","user","folder","folders","files","command",
        "publisher","title","location","activeprocesses"
    };
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SensitiveLookup=
        SensitiveFields.GetAlternateLookup<ReadOnlySpan<char>>();

    // Fixed category positions only. Never echo labels, arbitrary keys or input objects.
    internal static object Card(JsonElement input){
        var mode=input.GetProperty("mode").GetString();
        if(mode is not ("disk" or "ai" or "changes" or "delete" or "quarantine" or "preview" or "processed"))
            throw new ArgumentException("Invalid card mode.",nameof(input));
        var bytes=input.GetProperty("bytes").GetInt64();
        var count=input.GetProperty("count").GetInt64();
        var seconds=input.GetProperty("seconds").GetDouble();
        var parts=input.GetProperty("parts");
        if(bytes<0 && mode!="changes" || count<0 || !double.IsFinite(seconds) || seconds<0 || parts.GetArrayLength()!=8)
            throw new ArgumentException("Invalid card metrics.",nameof(input));
        var values=parts.EnumerateArray().Select(x=>x.GetInt64()).ToArray();
        if(values.Any(x=>x<0))throw new ArgumentException("Negative card value.",nameof(input));
        return new Dictionary<string,object>{["mode"]=mode,["bytes"]=bytes,["count"]=count,["seconds"]=seconds,["parts"]=values};
    }

    internal static string Alias(string path,int index,bool directory=false){
        var ext=System.IO.Path.GetExtension(path)?.ToLowerInvariant();
        string kind=directory?L.T("Folder"):ext switch {
            ".gguf" or ".safetensors"=>L.T("Model"),
            ".zip" or ".7z" or ".iso" or ".rar"=>L.T("Archive"),
            _=>L.T("File")
        };
        return kind+" "+Ordinal(index);
    }
    internal static string Ordinal(int index)=>"#"+(index+1);
    internal static string Kind(string value)=>value is "ai" or "undo" or "cleanup" or "sweeper" or "dev" or "update-check" or "leftovers" or "tweak" or "purge" or "games" or "copies" or "quarantine" or "disk" or "file" or "close" or "uninstall" or "shellnew" or "registry" or "startup" or "rules" or "system-update"?value:"other";
    internal static string Status(string value)=>value is "ok" or "partial" or "declined" or "missing" or "conflict" or "completed" or "cancelled" or "failed"?value:"other";

    static bool IsSensitive(string name)=>name.Length is >0 and <=15 && SensitiveFields.Contains(name);
    static bool IsSensitive(ReadOnlySpan<byte> utf8){
        if(utf8.Length is 0 or >15)return false;
        Span<char> chars=stackalloc char[15];
        for(int i=0;i<utf8.Length;i++){
            byte b=utf8[i];
            if(b>=128)return false;
            chars[i]=(char)b;
        }
        return SensitiveLookup.Contains(chars[..utf8.Length]);
    }

    sealed class PooledBufferWriter(int initialCapacity) : IBufferWriter<byte>, IDisposable {
        byte[] buffer=ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity,256));
        int written;
        internal ReadOnlySpan<byte> WrittenSpan=>buffer.AsSpan(0,written);
        public void Advance(int count)=>written+=count;
        public Memory<byte> GetMemory(int sizeHint=0){Ensure(sizeHint);return buffer.AsMemory(written);}
        public Span<byte> GetSpan(int sizeHint=0){Ensure(sizeHint);return buffer.AsSpan(written);}
        void Ensure(int sizeHint){
            int need=Math.Max(sizeHint,256);
            if(buffer.Length-written>=need)return;
            byte[] next=ArrayPool<byte>.Shared.Rent(Math.Max(buffer.Length*2,written+need));
            buffer.AsSpan(0,written).CopyTo(next);
            ArrayPool<byte>.Shared.Return(buffer);
            buffer=next;
        }
        public void Dispose(){
            if(buffer!=null){ArrayPool<byte>.Shared.Return(buffer);buffer=null;}
        }
    }

    // Single-pass UTF-8 streaming redaction avoids allocating a mutable JsonNode DOM.
    internal static string FilterJson(string json){
        int maxUtf8=Encoding.UTF8.GetMaxByteCount(json.Length);
        byte[] rented=ArrayPool<byte>.Shared.Rent(maxUtf8);
        try{
            int utf8Len=Encoding.UTF8.GetBytes(json,rented);
            using var output=new PooledBufferWriter(utf8Len);
            using var writer=new Utf8JsonWriter(output);
            var reader=new Utf8JsonReader(rented.AsSpan(0,utf8Len));
            var maskStack=new Stack<bool>(16);
            bool currentSensitive=false,inDict=false;
            int dictDepth=0;
            while(reader.Read()){
                switch(reader.TokenType){
                    case JsonTokenType.PropertyName:{
                        bool isDictProp=!inDict && reader.ValueTextEquals("dict"u8);
                        if(!inDict){
                            currentSensitive=reader.ValueIsEscaped
                                ?IsSensitive(reader.GetString())
                                :IsSensitive(reader.ValueSpan);
                        }
                        if(reader.ValueIsEscaped)writer.WritePropertyName(reader.GetString());
                        else writer.WritePropertyName(reader.ValueSpan);
                        if(isDictProp){inDict=true;dictDepth=-1;}
                        break;
                    }
                    case JsonTokenType.StartObject:
                        writer.WriteStartObject();
                        if(inDict){
                            if(dictDepth<0)dictDepth=1;
                            else dictDepth++;
                        }
                        maskStack.Push(false);
                        currentSensitive=false;
                        break;
                    case JsonTokenType.EndObject:
                        writer.WriteEndObject();
                        if(maskStack.Count>0)maskStack.Pop();
                        if(inDict && --dictDepth<=0){inDict=false;dictDepth=0;}
                        currentSensitive=false;
                        break;
                    case JsonTokenType.StartArray:
                        writer.WriteStartArray();
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        maskStack.Push(!inDict && (currentSensitive || (maskStack.Count>0 && maskStack.Peek())));
                        currentSensitive=false;
                        break;
                    case JsonTokenType.EndArray:
                        writer.WriteEndArray();
                        if(maskStack.Count>0)maskStack.Pop();
                        currentSensitive=false;
                        break;
                    case JsonTokenType.String:{
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        bool redact=!inDict && (currentSensitive || (maskStack.Count>0 && maskStack.Peek()));
                        if(redact)writer.WriteStringValue(RedactedUtf8);
                        else if(reader.ValueIsEscaped)writer.WriteStringValue(reader.GetString());
                        else writer.WriteStringValue(reader.ValueSpan);
                        currentSensitive=false;
                        break;
                    }
                    case JsonTokenType.Number:
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        writer.WriteRawValue(reader.ValueSpan,skipInputValidation:true);
                        currentSensitive=false;
                        break;
                    case JsonTokenType.True:
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        writer.WriteBooleanValue(true);
                        currentSensitive=false;
                        break;
                    case JsonTokenType.False:
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        writer.WriteBooleanValue(false);
                        currentSensitive=false;
                        break;
                    case JsonTokenType.Null:
                        if(inDict && dictDepth<0){inDict=false;dictDepth=0;}
                        writer.WriteNullValue();
                        currentSensitive=false;
                        break;
                }
            }
            writer.Flush();
            return Encoding.UTF8.GetString(output.WrittenSpan);
        }finally{
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
