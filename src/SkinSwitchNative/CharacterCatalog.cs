using System.Text.Json;

namespace SkinSwitchNative;

internal record MaterialMap(string Group,string Kind,string Hash,string Stem,string Slot=null);
internal record Component(string Name,string Position,string Blend,string Texcoord,string Ib,
    string[] Groups,int[] First,MaterialMap[] Materials,string MeshSlot=null,MeshLayout Layout=null);
internal record Costume(string Id,string Character,Component[] Components);
internal record NativeBody(string Prefix,string Slot,MeshLayout Layout,int[] First);
internal record OtherObject(string Name,string Group,string[] Hashes) {
    static readonly OtherObject[] all=Load();
    static OtherObject[] Load(){
        using var stream=typeof(OtherObject).Assembly.GetManifestResourceStream("other-objects.json");
        return JsonSerializer.Deserialize<OtherObject[]>(stream);
    }
    internal string Description=>Locale.Text("report.detail",Group switch {"NPCData"=>Locale.Text("characterCatalog.NonPlayerCharacter"),"WeaponData"=>Locale.Text("characterCatalog.Weapon"),"SkillData"=>Locale.Text("characterCatalog.SkillObject"),"EnemyData"=>Locale.Text("characterCatalog.Enemy"),_=>Locale.Text("characterCatalog.SeparateObject")},Name);
    internal static OtherObject Match(IEnumerable<string> hashes){
        var seen=hashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates=all.Select(o=>(Object:o,Count:o.Hashes.Count(seen.Contains))).Where(v=>v.Count>=2).OrderByDescending(v=>v.Count).Take(2).ToArray();
        return candidates.Length>0 && (candidates.Length==1 || candidates[0].Count>candidates[1].Count)?candidates[0].Object:null;
    }
}
internal record CharacterCatalog(Costume[] Costumes,Slot[] Slots,Dictionary<string,string> Files,NativeBody[] Bodies=null) {
    internal Costume WithNativeBody(Costume costume){
        var bodies=(Bodies??[]).Where(b=>b.Prefix==costume.Id).ToArray();
        if(bodies is not [var body] || costume.Components.Any(p=>p.MeshSlot==body.Slot))return costume;
        var matches=costume.Components.Where(p=>p.Layout==null && p.Position.Length>0 && p.Ib.Length>0 && p.First.SequenceEqual(body.First)).ToArray();
        if(matches is not [var part])return costume;
        // Alternate outfits can share an export layout. Resolve texture roles only
        // to targets owned by this outfit, using corroborating hashes for aliases.
        var siblings=Costumes.SelectMany(c=>c.Components).Where(p=>p.Layout!=null && p.Position==part.Position && p.Ib==part.Ib &&
            p.Texcoord==part.Texcoord && p.Blend==part.Blend && p.Groups.SequenceEqual(part.Groups) && p.First.SequenceEqual(part.First)).ToArray();
        MaterialMap Resolve(MaterialMap map){
            if(map.Slot!=null)return map;
            var named=Profile.NamedSlots(map.Stem,costume.Character);
            if(named is [var slot])return map with {Slot=slot.Name};
            var roles=siblings.SelectMany(p=>p.Materials).Where(m=>m.Group==map.Group && m.Kind==map.Kind && m.Hash.Length>0 &&
                m.Hash==map.Hash && m.Slot!=null).Select(m=>m.Slot.Split("_Tex_",StringSplitOptions.None)).Where(s=>s.Length==2)
                .Select(s=>"_Tex_"+s[1]).Distinct().ToArray();
            if(roles is not [var role])return map;
            var local=Profile.Current.Targets.Where(s=>s.Character==costume.Character && s.Binding==null &&
                s.Name.EndsWith(role,StringComparison.OrdinalIgnoreCase)).ToArray();
            return local is [var target]?map with {Slot=target.Name}:map;
        }
        var resolved=part with {MeshSlot=body.Slot,Layout=body.Layout,Materials=part.Materials.Select(Resolve).ToArray()};
        return costume with {Components=costume.Components.Select(p=>p==part?resolved:p).ToArray()};
    }
    internal static readonly CharacterCatalog Current=Load();
    static CharacterCatalog Load() {
        using var resource=typeof(CharacterCatalog).Assembly.GetManifestResourceStream("characters.json");
        return resource==null?new([],[],new()):JsonSerializer.Deserialize<CharacterCatalog>(resource);
    }
}
