using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    Dictionary<string,ControlForms> ModelControls(Costume costume,Dictionary<MeshLayout,string> visibility,
        IEnumerable<Dictionary<string,string>> roots,ILookup<string,Dictionary<string,string>> lists,
        List<DrawAxis> axes,SelectorSum[] computed){
        var profile=ModelForms.For(costume.Character);
        if(profile==null)return null;
        var markers=visibility.GroupBy(p=>p.Value,Ci)
            .Select(g=>(g.Key,Form:g.Aggregate((ModelForm)0,(f,p)=>f|profile.Mesh(p.Key.Name))))
            .Where(p=>p.Form!=ModelForm.Both).ToDictionary(p=>p.Key,p=>p.Form,Ci);
        var forms=new Dictionary<string,ModelForm>(Ci);
        var shared=new HashSet<string>(Ci);
        int steps=0;
        foreach(var root in roots){
            string hash=root["hash"];
            var targets=costume.Components.Where(c=>new[]{c.Position,c.Ib,c.Texcoord,c.Blend}.Contains(hash,Ci) ||
                c.Materials.Any(m=>Ci.Equals(hash,m.Hash))).Select(c=>profile.Mesh(c.Name)).Distinct().ToArray();
            foreach(var target in targets.DefaultIfEmpty(ModelForm.Both))
                foreach(var form in new[]{ModelForm.Human,ModelForm.Water})
                    if((target&form)!=0)Walk(root,form,target==ModelForm.Both,[],new());
        }
        // Both sides of an opaque condition may contribute. Only suppress a control
        // when a stock component or a proven renderer-presence flag excludes it.
        void Walk(Dictionary<string,string> section,ModelForm form,bool isShared,HashSet<string> inherited,HashSet<Dictionary<string,string>> path){
            if(steps>=65536 || !path.Add(section))return;
            bool possible=true;
            var branches=new Stack<(bool Parent,bool Remaining,HashSet<string> Tests)>();
            foreach(string line in Commands(section)){
                if(++steps>=65536)break;
                if(Ci.Equals(line,"endif")){
                    if(branches.TryPop(out var ended))possible=ended.Parent;
                    continue;
                }
                if(Ci.Equals(line,"else")){
                    if(branches.TryPeek(out var prior))possible=prior.Parent && prior.Remaining;
                    continue;
                }
                var branch=BranchLine.Match(line);
                if(branch.Success){
                    var entry=(Parent:possible,Remaining:true,Tests:new HashSet<string>(Ci));
                    if(!Ci.Equals(branch.Groups[1].Value,"if") && branches.TryPop(out var prior))entry=prior;
                    string expr=branch.Groups[2].Value;
                    bool? result=Condition(expr,form);
                    if(entry.Remaining && result==null)entry.Tests.UnionWith(Regex.Matches(expr,ManifestLinks.Variable).Select(m=>m.Value));
                    possible=entry.Parent && entry.Remaining && result!=false;
                    entry.Remaining&=result!=true;
                    branches.Push(entry);continue;
                }
                if(!possible)continue;
                var pair=line.Split('=',2,StringSplitOptions.TrimEntries);if(pair.Length!=2)continue;
                var tests=branches.SelectMany(b=>b.Tests).Concat(inherited).ToHashSet(Ci);
                if(Ci.Equals(pair[0],"run") && lists.Contains(pair[1])){
                    foreach(var called in lists[pair[1]])Walk(called,form,isShared,tests,path);
                }else foreach(string v in tests){
                    forms[v]=forms.GetValueOrDefault(v)|form;
                    if(isShared)shared.Add(v);
                }
            }
            path.Remove(section);
        }
        bool? Condition(string expr,ModelForm form){
            bool uncertain=false;
            foreach(string group in expr.Split("||")){
                bool can=true,known=true;
                foreach(string term in group.Split("&&")){
                    var m=ParseTest(term.Trim());
                    if(!m.Success || !markers.TryGetValue(m.Groups[1].Value,out var trigger) || !int.TryParse(m.Groups[3].Value,out int value)){known=false;continue;}
                    can&=Compare(form==trigger?1:0,m.Groups[2].Value,value);
                }
                if(can && known)return true;
                uncertain|=can;
            }
            return uncertain?null:false;
        }
        foreach(var sum in computed)foreach(var input in sum.Inputs){
            forms[input]=forms.GetValueOrDefault(input)|forms.GetValueOrDefault(sum.Target);
            if(shared.Contains(sum.Target))shared.Add(input);
        }
        var controls=new Dictionary<string,ControlForms>(Ci);
        foreach(var axis in axes){
            FormSwitch mode=null;
            if(axis.Variables is [var v] && markers.TryGetValue(v,out var trigger) && axis.Rows.Length==2){
                int human=Array.FindIndex(axis.Rows,r=>r[0]==(trigger==ModelForm.Human?1:0));
                int water=Array.FindIndex(axis.Rows,r=>r[0]==(trigger==ModelForm.Water?1:0));
                if(human>=0 && water>=0)mode=new(human,water);
            }
            var scope=steps>=65536?ModelForm.Both:axis.Variables.Aggregate((ModelForm)0,(f,k)=>f|forms.GetValueOrDefault(k,ModelForm.Both));
            controls[axis.Key]=new(scope,axis.Variables.Any(shared.Contains),mode);
        }
        return controls;
    }
}
