using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

internal static class AssemblyFootprint {
    internal static void Report(string assembly){
        if(assembly is not ("Core.dll" or "App.dll"))throw new ArgumentException("Expected Core.dll or App.dll.");
        var temp=Directory.CreateTempSubdirectory("CleanupPE-");
        try{
            string copy=Path.Combine(temp.FullName,assembly);
            File.Copy(Path.Combine(AppContext.BaseDirectory,assembly),copy);
            using var stream=File.OpenRead(copy);
            using var pe=new PEReader(stream);
            var metadata=pe.GetMetadataReader();
            var types=metadata.TypeDefinitions.Select(handle=>{
                var type=metadata.GetTypeDefinition(handle);
                var methods=type.GetMethods();
                int il=0;
                foreach(var method in methods){
                    int rva=metadata.GetMethodDefinition(method).RelativeVirtualAddress;
                    if(rva!=0)il+=pe.GetMethodBody(rva).GetILReader().Length;
                }
                var parent=type.GetDeclaringType();
                return (Name:metadata.GetString(type.Name),Owner:parent.IsNil?"":metadata.GetString(metadata.GetTypeDefinition(parent).Name),
                    Methods:methods.Count,Fields:type.GetFields().Count,Il:il);
            }).ToArray();
            Console.WriteLine($"{assembly} raw={stream.Length} metadata={pe.GetMetadata().Length} #US={metadata.GetHeapSize(HeapIndex.UserString)} IL={types.Sum(t=>t.Il)} types={types.Length} methods={metadata.MethodDefinitions.Count} anonymous={types.Count(t=>t.Name.StartsWith("<>f__AnonymousType",StringComparison.Ordinal))}");
            foreach(var section in pe.PEHeaders.SectionHeaders)Console.WriteLine($"{section.Name} raw={section.SizeOfRawData}");
            foreach(var type in types.OrderByDescending(t=>t.Il).Take(15))
                Console.WriteLine($"{(type.Owner==""?"":type.Owner+".")}{type.Name} IL={type.Il} methods={type.Methods} fields={type.Fields}");
            var strings=pe.GetMetadata().GetReader(metadata.GetHeapMetadataOffset(HeapIndex.UserString),metadata.GetHeapSize(HeapIndex.UserString));
            strings.ReadByte(); // Reserved empty string.
            var literals=new System.Collections.Generic.List<(string Text,int Bytes)>();
            while(strings.RemainingBytes>0){
                int length=strings.ReadCompressedInteger();
                if(length==0)continue;
                if(length>strings.RemainingBytes||(length&1)==0)throw new BadImageFormatException("Invalid #US entry.");
                string value=strings.ReadUTF16(length-1);
                strings.ReadByte(); // Special-character marker.
                literals.Add((value,length));
            }
            Console.WriteLine($"#US entries={literals.Count} duplicateValues={literals.Count-literals.Select(x=>x.Text).Distinct().Count()}");
            foreach(var literal in literals.OrderByDescending(x=>x.Bytes).Take(12))
                Console.WriteLine($"#US {literal.Bytes} bytes {System.Text.Json.JsonSerializer.Serialize(literal.Text[..Math.Min(literal.Text.Length,76)])}");
        }finally{
            temp.Delete(true);
        }
    }
}
