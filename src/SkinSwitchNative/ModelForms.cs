namespace SkinSwitchNative;

[Flags]
internal enum ModelForm { Human=1,Water=2,Both=Human|Water }

internal sealed record FormSwitch(int Human,int Water) {
    internal int Row(ModelForm form)=>form==ModelForm.Water?Water:Human;
}
internal sealed record ControlForms(ModelForm Forms,bool SharedMesh=false,FormSwitch Switch=null);

// These are components of the stock model, independent of mod filenames and key labels.
internal sealed class ModelForms {
    static readonly ModelForms vodyanitsa=new();
    internal static ModelForms For(string character)=>character=="Vodyanitsa"?vodyanitsa:null;
    internal ModelForm Mesh(string name)=>name switch {
        "Dress" or "Ribbon02"=>ModelForm.Human,
        "Tail" or "TailDress"=>ModelForm.Water,
        _=>ModelForm.Both
    };
    readonly Dictionary<string,ModelForm> textures=new(StringComparer.OrdinalIgnoreCase);
    ModelForms(){
        var costume=CharacterCatalog.Current.Costumes.FirstOrDefault(c=>c.Id=="Vodyanitsa");
        foreach(var c in costume?.Components??[])foreach(var m in c.Materials){
            var route=Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+m.Stem)??m.Slot;
            void Register(string slot){if(slot!=null)textures[slot]=textures.GetValueOrDefault(slot)|Mesh(c.Name);}
            Register(m.Slot);
            Register(route);
            if(route!=null)Register(Profile.ByName.GetValueOrDefault(route)?.Binding?.Template);
        }
    }
    internal ModelForm Texture(string slot)=>textures.GetValueOrDefault(slot,ModelForm.Both);
    internal ModelForm Target(string slot,long? id){
        if(id==null)return Texture(slot);
        var c=CharacterCatalog.Current.Costumes.First(c=>c.Id=="Vodyanitsa").Components.FirstOrDefault(c=>c.MeshSlot==slot && c.Layout?.ObjectId==id);
        return Mesh(c?.Name);
    }
    internal static List<Choice> Combine(List<Choice> primary,List<Choice> alternate,ModelForm selected,ModelForms profile){
        var other=selected==ModelForm.Human?ModelForm.Water:ModelForm.Human;
        var result=new List<Choice>();
        foreach(var set in primary.Select(c=>(Item:c,Main:true)).Concat(alternate.Select(c=>(Item:c,Main:false))).GroupBy(p=>p.Item.Slot.Name)){
            var first=set.First().Item;
            if(first.Parts==null){
                var source=set.FirstOrDefault(p=>p.Main==(profile.Texture(set.Key)!=other)).Item;
                if(source!=null)result.Add(source);
                continue;
            }
            var parts=set.SelectMany(p=>p.Item.Parts.Where(m=>p.Main==(profile.Mesh(m.Layout.Name)!=other))).ToList();
            if(parts.Count>0)result.Add(first with {Parts=parts});
        }
        return result;
    }
}
