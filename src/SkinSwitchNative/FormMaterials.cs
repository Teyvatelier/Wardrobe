using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace SkinSwitchNative;

internal record FormDonor(string Target,long ObjectId,string Cab,Slot Host,Dictionary<string,string> Properties) {
    internal IEnumerable<Slot> Slots=>Properties.Select(p=>Host with {
        Name=Host.Name+p.Key,Binding=new(Host.Name,p.Value,p.Key,FormCopy:true)});
}
internal record FormVariant(string Character,string BaseTrigger,string AlternateTrigger,string MenuTrigger,string Transition,
    FormDonor[] Donors,Dictionary<string,TextureSource> Templates,Dictionary<string,string> Files) {
    internal static readonly FormVariant[] All=Load();
    static FormVariant[] Load(){
        using var stream=typeof(FormVariant).Assembly.GetManifestResourceStream("form-variants.json");
        return JsonSerializer.Deserialize<FormVariant[]>(stream);
    }
    internal static Dictionary<string,FormDonor> Redirects(Slot transition,IEnumerable<Skin> skins) {
        var resources=skins.SelectMany(s=>s.Textures).SelectMany(t=>(t.AdditionalSlots??[]).Prepend(t.Slot)).ToHashSet();
        return All.Where(f=>f.Transition==transition.Name).SelectMany(f=>f.Donors)
            .Where(d=>d.Slots.Any(s=>resources.Contains(s.Name))).ToDictionary(d=>d.Target);
    }
}

// The game copies a list of shader properties into each target material during a form change.
// Keep the game's list for every other renderer. Give an edited renderer its own filtered copy.
internal sealed record FormProfile(Slot[] Assets,Dictionary<string,Dictionary<string,string[]>> Materials) {
    static readonly FormProfile[] profiles=Load();
    static FormProfile[] Load() {
        using var json=typeof(FormProfile).Assembly.GetManifestResourceStream("forms.json");
        return JsonSerializer.Deserialize<FormProfile[]>(json);
    }
    internal static Slot Alternate(string character,Slot standard) {
        var form=profiles.SingleOrDefault(f=>f.Assets[0].Character==character);
        var variant=FormVariant.All.SingleOrDefault(f=>f.Character==character);
        if(form==null || variant==null)return null;
        var candidates=variant.Donors.SelectMany(d=>d.Slots.Where(s=>
            form.Materials[d.Target][s.Binding.Property].Contains(standard.Name))).ToArray();
        return candidates.Length==1?candidates[0]:null;
    }
    internal static IEnumerable<(Slot slot,Dictionary<string,HashSet<string>> protectedMaps)> For(IEnumerable<Skin> skins) =>
        skins.SelectMany(s=>For(s.Character,s.Textures.SelectMany(t=>(t.AdditionalSlots??[]).Prepend(t.Slot))));
    internal static IEnumerable<(Slot slot,Dictionary<string,HashSet<string>> protectedMaps)> For(string character,IEnumerable<string> resources) {
        var slots=resources.ToHashSet();
        var alternates=FormVariant.All.Where(v=>v.Character==character).SelectMany(v=>v.Donors)
            .SelectMany(d=>d.Slots.Where(s=>slots.Contains(s.Name)).Select(s=>(d.Target,s.Binding.Property))).ToHashSet();
        foreach(var form in profiles.Where(p=>p.Assets[0].Character==character)){
            var maps=new Dictionary<string,HashSet<string>>();
            foreach(var (material,rules) in form.Materials){
                var properties=rules.Where(v=>v.Value.Any(slots.Contains)).Select(v=>v.Key).ToHashSet();
                properties.RemoveWhere(p=>alternates.Contains((material,p)));
                if(properties.Count>0 || alternates.Any(a=>a.Target==material))maps.Add(material,properties);
            }
            if(maps.Count>0)foreach(var asset in form.Assets)yield return(asset,maps);
        }
    }
}

internal static class FormMaterials {
    static int I(byte[] b,int at)=>BitConverter.ToInt32(b,at);
    static long L(byte[] b,int at)=>BitConverter.ToInt64(b,at);
    static void Put(byte[] b,int at,int value)=>BitConverter.TryWriteBytes(b.AsSpan(at),value);
    static int Align4(int n)=>(n+3)&~3;
    static void Check(bool ok){if(!ok)throw new InvalidDataException(Locale.Text("formMaterials.TheFormChangeMaterialsCouldNotBeMatched"));}
    static byte[] Slice(byte[] raw,ProbeObject obj)=>raw.AsSpan(obj.Offset,obj.Size).ToArray();

    internal static int Write(Slot asset,Dictionary<string,HashSet<string>> maps,string stock,string work,string output,Dictionary<string,FormDonor> redirects=null) {
        using var input=File.OpenRead(stock);input.Position=asset.Offset;
        var original=new byte[asset.Length];input.ReadExactly(original);Check(Files.Hash(original)==asset.Sha);
        string tmp=Path.Combine(work,"form-original.blk");File.WriteAllBytes(tmp,original);
        var bundle=BlbProbe.Inspect(tmp);Check(bundle.Nodes.Length==1 && asset.Length==asset.Extent);
        var before=BlbProbe.Extract(bundle);var after=Filter(before,maps,redirects);
        File.WriteAllBytes(output,BlbWriter.RepackPreservingBlocks(bundle,before,after,2));
        var check=BlbProbe.Inspect(output);
        Check(check.Nodes.Length==1 && check.Nodes[0].Path==bundle.Nodes[0].Path && BlbProbe.Extract(check).AsSpan().SequenceEqual(after));
        return checked((int)new FileInfo(output).Length);
    }

    internal static byte[] Filter(byte[] before,Dictionary<string,HashSet<string>> maps,Dictionary<string,FormDonor> redirects=null){
        var objects=SerializedProbe.Objects(before);var byId=objects.ToDictionary(o=>o.ID);
        var owner=objects.Single(o=>o.ClassID==1);
        var bundle=objects.Single(o=>o.ClassID==142);
        var updates=new Dictionary<long,byte[]>();
        var copies=new List<(long Id,ProbeObject Source,byte[] Bytes)>();
        var externalCopies=new HashSet<(int File,long Id)>();
        var found=new HashSet<string>();
        foreach(var controller in objects.Where(o=>o.ClassID==114)){
            var data=Slice(before,controller);
            foreach(var (target,properties) in maps){
                var name=Encoding.ASCII.GetBytes(target);
                for(int i=0;i+4+Align4(name.Length)+36<=data.Length;i+=4){
                    if(I(data,i)!=name.Length || !data.AsSpan(i+4,name.Length).SequenceEqual(name))continue;
                    int source=i+4+Align4(name.Length);
                    Check(found.Add(target) && I(data,source)>0 && L(data,4)==owner.ID);
                    if(redirects?.TryGetValue(target,out var donor)==true){
                        // The entry hash fixes the external CAB table. Keep its index and replace only this row's path ID.
                        Check(L(data,source+4)==donor.ObjectId);
                        externalCopies.Add((I(data,source),NativeMaterialTexture.FormMaterialId));
                        BitConverter.TryWriteBytes(data.AsSpan(source+4),NativeMaterialTexture.FormMaterialId);
                        updates[controller.ID]=data;
                    }
                    // The two local references describe which properties to copy during the transition.
                    foreach(int at in new[]{source+12,source+24}){
                        Check(I(data,at)==0 && byId.ContainsKey(L(data,at+4)));
                        var list=byId[L(data,at+4)];
                        Check(list.ClassID==114 && L(before,list.Offset+4)==owner.ID);
                        var script=byId[L(before,list.Offset+20)];
                        Check(script.ClassID==115 && SerializedProbe.Name(before,script)=="ShaderProperty_General");
                        var bytes=FilterList(Slice(before,list),properties);
                        if(bytes.Length==list.Size)continue;
                        var copy=copies.FirstOrDefault(c=>c.Source.ID==list.ID && c.Bytes.AsSpan().SequenceEqual(bytes));
                        if(copy.Bytes==null){
                            copy=(checked(objects.Max(o=>o.ID)+copies.Count+1),list,bytes);copies.Add(copy);
                        }
                        BitConverter.TryWriteBytes(data.AsSpan(at+4),copy.Id);updates[controller.ID]=data;
                    }
                }
            }
        }
        Check(found.SetEquals(maps.Keys));
        if(copies.Count==0 && externalCopies.Count==0)return before;
        var ids=copies.Select(c=>c.Id).ToArray();
        var go=Slice(before,owner);int components=I(go,0);
        bool References(byte[] b,int at,int count,long id)=>Enumerable.Range(0,count).Any(i=>I(b,at+i*12)==0 && L(b,at+i*12+4)==id);
        Check(copies.All(c=>References(go,4,components,c.Source.ID)));
        if(ids.Length>0)updates[owner.ID]=AddReferences(go,0,ids.Select(id=>(0,id)).ToArray());
        var ab=Slice(before,bundle);int preload=4+Align4(I(ab,0)),count=I(ab,preload);
        int containers=preload+4+12*count;
        Check(I(ab,containers)==1 && copies.All(c=>References(ab,preload+4,count,c.Source.ID)));
        int range=containers+8+Align4(I(ab,containers+4));
        Check(I(ab,range)==0 && I(ab,range+4)==count && I(ab,range+8)==0 && L(ab,range+12)==owner.ID);
        var extra=ids.Select(id=>(0,id)).Concat(externalCopies).ToArray();
        Put(ab,range+4,count+extra.Length);
        updates[bundle.ID]=AddReferences(ab,preload,extra);
        var changed=NativeGeometry.ReplaceObjects(before,objects,updates);
        return copies.Count==0?changed:AppendCopies(changed,copies);
    }

    static byte[] FilterList(byte[] list,HashSet<string> keepOnSkin){
        const int countAt=56;
        int count=I(list,countAt),pos=countAt+4,removed=0;Check(count is >=0 and <=128);
        using var output=new MemoryStream();output.Write(list,0,pos);
        for(int i=0;i<count;i++){
            int start=pos,kind=I(list,pos),length=I(list,pos+4);Check(length is >0 and <=256);
            var property=Encoding.ASCII.GetString(list,pos+8,length);pos+=8+Align4(length);
            if(kind==5 && keepOnSkin.Contains(property))removed++;
            else output.Write(list,start,pos-start);
        }
        output.Write(list,pos,list.Length-pos);
        var result=output.ToArray();Put(result,countAt,count-removed);return result;
    }

    internal static byte[] AddReferences(byte[] bytes,int countAt,(int File,long Id)[] ids){
        int count=I(bytes,countAt),end=countAt+4+count*12;
        var result=new byte[bytes.Length+12*ids.Length];
        bytes.AsSpan(0,end).CopyTo(result);Put(result,countAt,count+ids.Length);
        bytes.AsSpan(end).CopyTo(result.AsSpan(end+12*ids.Length));
        for(int i=0;i<ids.Length;i++){
            Put(result,end+i*12,ids[i].File);BitConverter.TryWriteBytes(result.AsSpan(end+i*12+4),ids[i].Id);
        }
        return result;
    }

    internal static byte[] AppendCopies(byte[] raw,List<(long Id,ProbeObject Source,byte[] Bytes)> copies){
        var objects=SerializedProbe.Objects(raw);
        int first=objects.Min(o=>o.OffsetField)-8,tail=objects.Max(o=>o.SizeField)+8;
        int countAt=Enumerable.Range(first-7,4).Single(at=>I(raw,at)==objects.Length);
        int metaEnd=20+BinaryPrimitives.ReadInt32BigEndian(raw),data=BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(12));
        int extra=20*copies.Count;Check(metaEnd+extra<=data && tail==first+20*objects.Length);
        var result=new byte[copies.Aggregate(raw.Length,(n,c)=>checked(((n+7)&~7)+c.Bytes.Length))];
        raw.CopyTo(result,0);Array.Copy(raw,tail,result,tail+extra,metaEnd-tail);
        Put(result,countAt,objects.Length+copies.Count);
        BinaryPrimitives.WriteInt32BigEndian(result,metaEnd+extra-20);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4),result.Length);
        int end=raw.Length;
        foreach(var copy in copies){
            end=(end+7)&~7;BitConverter.TryWriteBytes(result.AsSpan(tail),copy.Id);
            Put(result,tail+8,end-data);Put(result,tail+12,copy.Bytes.Length);
            Put(result,tail+16,I(raw,copy.Source.SizeField+4));
            copy.Bytes.CopyTo(result,end);end+=copy.Bytes.Length;tail+=20;
        }
        var verified=SerializedProbe.Objects(result).ToDictionary(o=>o.ID);
        Check(copies.All(c=>verified[c.Id].ClassID==c.Source.ClassID && result.AsSpan(verified[c.Id].Offset,verified[c.Id].Size).SequenceEqual(c.Bytes)));
        return result;
    }
}
