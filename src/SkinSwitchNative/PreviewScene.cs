using System.Numerics;

namespace SkinSwitchNative;

internal record PreviewVertex(Vector3 Position,Vector3 Normal,Vector2 Uv);
internal record PreviewPart(PreviewVertex[] Vertices,int[] Indices,PreviewTexture Texture,string Name,PreviewTexture LightMap=null,bool Transparent=false);

// Variants often share materials. Keep a bounded set of immutable decoded textures for the gallery.
internal sealed class PreviewMaterials {
    internal readonly record struct Key(string Game,string Sha,string ObjectName,PreviewTile? Tile);
    readonly Dictionary<Key,(PreviewTexture Texture,long Used)> entries=[];
    long used,bytes;
    internal PreviewTexture Find(Key key) {
        lock(entries){
            if(!entries.TryGetValue(key,out var item))return null;
            entries[key]=(item.Texture,++used);
            return item.Texture;
        }
    }
    internal void Remember(Key key,PreviewTexture texture) {
        lock(entries){
            if(entries.ContainsKey(key))return;
            entries.Add(key,(texture,++used));
            bytes+=texture.Pixels.LongLength*4;
            while(bytes>64L*1024*1024){
                var oldest=entries.MinBy(p=>p.Value.Used);
                entries.Remove(oldest.Key);bytes-=oldest.Value.Texture.Pixels.LongLength*4;
            }
        }
    }
}
internal sealed class PreviewScene {
    internal List<PreviewPart> Parts {get;}=[];
    internal PreviewTexture Atlas;
    internal bool MissingMaterial;
    internal bool MissingFacePart;
    internal string Caption=>Atlas!=null?Locale.Text("previewScene.OutfitColorTexture"):MissingFacePart?Locale.Text("previewScene.TheFaceCouldNotBeFullyReproducedIn"):
        MissingMaterial?Locale.Text("previewScene.SomeMaterialsHaveNoTexture"):"";

    // Read the selected variant first, then fill unchanged slots from this game's original resources.
    internal static PreviewScene Load(WardrobeLibrary library,Skin skin,string game,CancellationToken stop,PreviewMaterials materials=null,ModelForm form=ModelForm.Human) {
        NativeTextures.PreparePreview();
        var scene=new PreviewScene();
        DirectoryInfo scratch=null;
        try {
            var overrides=skin.Textures.SelectMany(t=>(t.AdditionalSlots??[]).Append(t.Slot).Select(s=>(s,t))).ToDictionary(p=>p.s,p=>p.t);
            var surfaces=new Dictionary<(string,PreviewTile?),PreviewTexture>();
            (ProbeBundle Bundle,byte[] Raw) Read(string slotName,TextureSource stock) {
                stop.ThrowIfCancellationRequested();
                string path;
                if(overrides.TryGetValue(slotName,out var host))path=Path.Combine(library.Folder(skin.Id),host.Slot+".blk");
                else {
                    var backup=Files.Beneath(game,".skinswitch-native/original/"+stock.File);
                    string file=File.Exists(backup)?backup:Files.Beneath(game,"GenshinImpact_Data/"+stock.File);
                    using var src=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    src.Position=stock.Offset;
                    var bytes=new byte[stock.Length];src.ReadExactly(bytes);
                    if(Files.Hash(bytes)!=stock.Sha)throw new InvalidDataException(Locale.Text("previewScene.TheBaseGameResourcesHaveChanged"));
                    scratch??=Directory.CreateTempSubdirectory("wardrobe-preview-");
                    path=Path.Combine(scratch.FullName,"base.blk");File.WriteAllBytes(path,bytes);
                }
                var bundle=BlbProbe.Inspect(path);
                return(bundle,BlbProbe.Extract(bundle));
            }
            PreviewTexture Surface(string name,PreviewTile? tile=null) {
                if(name==null)return null;
                Profile.ByName.TryGetValue(name,out var slot);
                if(slot?.Binding!=null && !overrides.ContainsKey(name))name=slot.Binding.Template;
                var local=(name,tile);
                if(surfaces.TryGetValue(local,out var cached))return cached;
                var stock=slot?.Binding!=null?Profile.Current.Template(slot.Binding.Template):
                    slot!=null?new TextureSource(slot.File,slot.Offset,slot.Length,slot.Sha):
                    Profile.Current.MaterialTemplates.GetValueOrDefault(name)??FacePreview.Current.Textures.GetValueOrDefault(name);
                if(stock==null)return null;
                var sha=overrides.TryGetValue(name,out var replacement)?replacement.Sha:stock.Sha;
                var key=new PreviewMaterials.Key(game,sha,name,tile);
                if(!string.IsNullOrEmpty(sha) && materials?.Find(key) is {} shared)return surfaces[local]=shared;
                (ProbeBundle bundle,byte[] raw) entry;
                try{entry=Read(name,stock);}
                catch(FileNotFoundException)when(!overrides.ContainsKey(name)){return surfaces[local]=null;}
                catch(DirectoryNotFoundException)when(!overrides.ContainsKey(name)){return surfaces[local]=null;}
                var (bundle,raw)=entry;
                var obj=SerializedProbe.Objects(raw).FirstOrDefault(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==name);
                if(obj==null||bundle.Nodes.Length!=2)return null;
                int f=obj.Offset+4+((BitConverter.ToInt32(raw,obj.Offset)+3)&~3);
                int Field(int n)=>BitConverter.ToInt32(raw,f+n);
                if(Field(20) is not (4 or 25))return null;
                var decoded=PreviewTexture.Decode(raw,checked(bundle.Nodes[1].Offset+Field(84)),Field(88),Field(8),Field(12),Field(24),stop,Field(20),tile:tile);
                if(!string.IsNullOrEmpty(sha))materials?.Remember(key,decoded);
                return surfaces[local]=decoded;
            }
            var catalog=CharacterCatalog.Current;
            var costumes=catalog.Costumes.Where(c=>c.Character==skin.Character).OrderByDescending(c=>c.Components.Count(v=>v.MeshSlot!=null && overrides.ContainsKey(v.MeshSlot)))
                .ThenByDescending(c=>c.Id==skin.Character).ToList();
            var costume=costumes.FirstOrDefault();
            var components=costume?.Components??[];
            var modelForms=ModelForms.For(skin.Character);
            string Map(Component component,string group,string kind) {
                var map=component?.Materials.FirstOrDefault(m=>m.Group==group && m.Kind.Equals(kind,StringComparison.OrdinalIgnoreCase));
                if(map==null)return null;
                return Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+map.Stem)??map.Slot;
            }
            string ByPart(string role,string kind="Diffuse")=>Profile.Current.Targets.FirstOrDefault(s=>s.Character==skin.Character && s.Binding==null &&
                s.Name.EndsWith("_Tex_"+role+"_"+kind,StringComparison.OrdinalIgnoreCase))?.Name;
            var baseBody=catalog.Bodies?.FirstOrDefault(b=>Profile.ByName[b.Slot].Character==skin.Character);
            var meshSlots=components.Select(c=>c.MeshSlot).Append(baseBody?.Slot).Where(n=>n!=null).Distinct().ToList();
            var layers=new Dictionary<SavedSurface,PreviewTexture>();
            foreach(var uses in (skin.TransparentSurfaces??[]).GroupBy(s=>s.Prefab)){
                var slot=Profile.ByName[uses.Key];var (bundle,raw)=Read(slot.Name,new(slot.File,slot.Offset,slot.Length,slot.Sha));
                var objects=SerializedProbe.Objects(raw).ToDictionary(o=>o.ID);
                foreach(var use in uses)layers[use]=TransparentPrefab.Preview(raw,objects[use.TextureId],bundle,stop);
            }
            foreach(string meshSlot in meshSlots) {
                var slot=Profile.ByName[meshSlot];
                byte[] raw;
                try{raw=Read(slot.Name,new(slot.File,slot.Offset,slot.Length,slot.Sha)).Raw;}
                catch(FileNotFoundException)when(!overrides.ContainsKey(slot.Name)){continue;}
                catch(DirectoryNotFoundException)when(!overrides.ContainsKey(slot.Name)){continue;}
                var objects=SerializedProbe.Objects(raw).Where(o=>o.ClassID==43).ToArray();
                var bodies=objects.Where(o=>SerializedProbe.Name(raw,o)=="Body").Take(2).ToArray();
                var bodyRig=bodies is [var body]?PreviewBindPose.Read(raw.AsSpan(body.Offset,body.Size)):null;
                foreach(var obj in objects){
                    if(skin.HiddenInPreview?.Any(p=>p.Slot==meshSlot && p.ObjectId==obj.ID)==true)continue;
                    string name=SerializedProbe.Name(raw,obj);
                    if(modelForms!=null && (modelForms.Mesh(name)&form)==0)continue;
                    var component=components.FirstOrDefault(c=>c.MeshSlot==meshSlot && c.Layout?.ObjectId==obj.ID);
                    bool face=FacePreview.IsPart(name);
                    var faceMaterials=face?FacePreview.Current.Materials(meshSlot,name):null;
                    if(faceMaterials is {Length:0} || (name=="EyeStar" && faceMaterials==null))continue;
                    if(component==null && !face && baseBody?.Layout.ObjectId!=obj.ID)continue;
                    if(component==null && !face)component=components.FirstOrDefault(c=>c.Name=="");
                    var data=raw.AsSpan(obj.Offset,obj.Size);
                    var extra=layers.Keys.Where(s=>s.Mesh==meshSlot && s.ObjectId==obj.ID).ToArray();
                    var mesh=ReadMesh(data,component?.Layout?.IndexField+48*extra.Count(s=>!s.ExistingGroup),stop,name=="Face_Eye");
                    if(mesh==null){
                        if(face && HasDrawnGroup(data))scene.MissingFacePart=true;
                        continue;
                    }
                    if(face && bodyRig!=null)PreviewBindPose.Read(data)?.Align(mesh.Value.Vertices,bodyRig);
                    for(int g=0;g<mesh.Value.Groups.Length;g++){
                        var indices=mesh.Value.Groups[g];if(indices.Length==0)continue;
                        string role=g==0 && mesh.Value.Groups.Length>1?"Hair":"Body";
                        var layer=extra.FirstOrDefault(s=>s.Extra==g);
                        string group=component?.Groups.ElementAtOrDefault(layer?.Group??g);
                        string texture=Map(component,group,"Diffuse");
                        if(face){
                            texture??=faceMaterials?.ElementAtOrDefault(g);
                            if(texture==null && name is "Face" or "Face_Eye" or "Brow"){
                                var facial=components.FirstOrDefault(c=>c.Name=="Face");
                                texture=Map(facial,facial?.Groups.ElementAtOrDefault(g),"Diffuse")??ByPart("Face");
                            }
                        }else texture??=ByPart(role);
                        var tile=layer==null && texture!=null && overrides.ContainsKey(texture)?PreviewTile.For(mesh.Value.Vertices,indices):null;
                        var surface=layer==null?Surface(texture,tile):layers[layer];
                        // Facial shadow maps encode a different lighting model.
                        var light=face?null:Surface(Map(component,group,"LightMap")??(component==null?ByPart(role,"Lightmap"):null),tile);
                        if(surface==null)scene.MissingMaterial=true;
                        if(surface==null && face)scene.MissingFacePart=true;
                        scene.Parts.Add(new(mesh.Value.Vertices,indices,surface,name,light,layer!=null));
                    }
                }
            }
            if(scene.Parts.Count==0){
                var colors=skin.Textures.SelectMany(t=>(t.AdditionalSlots??[]).Prepend(t.Slot)).Select(n=>Profile.ByName[n])
                    .Where(s=>s.Binding?.Property=="_MainTex" || s.Name.EndsWith("_Diffuse",StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(s=>s.Name.Contains("Body",StringComparison.OrdinalIgnoreCase));
                foreach(var color in colors){scene.Atlas=Surface(color.Name);if(scene.Atlas!=null)break;}
                if(scene.Atlas==null)throw new InvalidDataException(Locale.Text("previewScene.NoModelOrColorTextureIsAvailableFor"));
            }
            return scene;
        } finally {scratch?.Delete(true);}
    }

    static bool HasDrawnGroup(ReadOnlySpan<byte> mesh){
        if(mesh.Length<12)return false;
        int at=(BitConverter.ToInt32(mesh)+7)&~3;
        if(at<4 || at>mesh.Length-4)return false;
        int n=BitConverter.ToInt32(mesh[at..]);
        if(n is <1 or >64 || n*48>mesh.Length-at-4)return false;
        for(int g=0;g<n;g++)if(BitConverter.ToInt32(mesh[(at+8+g*48)..])!=0)return true;
        return false;
    }

    static (PreviewVertex[] Vertices,int[][] Groups)? ReadMesh(ReadOnlySpan<byte> mesh,int? indexField,CancellationToken stop,bool eyeLayers) {
        static int I(ReadOnlySpan<byte> b,int at)=>BitConverter.ToInt32(b[at..]);
        static Vector3 V(ReadOnlySpan<byte> b)=>new(BitConverter.ToSingle(b),BitConverter.ToSingle(b[4..]),BitConverter.ToSingle(b[8..]));
        int groups=(I(mesh,0)+7)&~3,n=I(mesh,groups);
        if(n is <1 or >64 || groups+4+48*n>mesh.Length)return null;
        int indices=0;
        for(int i=0;i<n;i++)indices=checked(indices+I(mesh,groups+8+i*48));
        if(indices<=0 || indices>mesh.Length/2)return null;
        // Facial meshes have blend shapes before their index data. Match the serialized
        // vertex header too, so a coincidentally equal integer cannot identify a buffer.
        int end=indexField??(mesh.Length-2*indices-64);
        for(int at=indexField??(groups+4+48*n);at<=end;at+=4){
            int size=I(mesh,at);
            if(size!=2L*indices && size!=4L*indices)continue;
            int width=I(mesh,at-4) switch {0=>2,1=>4,_=>0};
            if(width==0 || size!=(long)width*indices || size>mesh.Length-at-8)continue;
            int bones=(at+size+7)&~3;if(bones>mesh.Length-4)continue;
            int count=I(mesh,bones);
            if(count is <1 or >4194304)continue;
            int header=bones+4+count*32;
            if(header>mesh.Length-48 || I(mesh,header+4)!=count || I(mesh,header+8)!=8)continue;
            var channels=mesh.Slice(header+12,32);
            if(!channels[..8].SequenceEqual(new byte[]{0,0,0,3,0,12,0,3}) ||
                channels[12]!=1 || channels[14]!=0 || channels[15]!=2)continue;
            // Facial renderers can omit tangents. Their interleaved position and
            // normal stream then occupies 24 bytes per vertex instead of 40.
            int positionStride=channels[31]==0?24:channels[28..].SequenceEqual(new byte[]{0,24,0,4})?40:0;
            if(positionStride==0)continue;
            int start=header+48,uv=start+((count*positionStride+15)&~15),bytes=I(mesh,header+44);
            if(bytes<0 || bytes>mesh.Length-start || uv>start+bytes)continue;
            int stride=(start+bytes-uv)/count;
            if(stride<channels[13]+8 || uv+stride*count!=start+bytes)continue;
            stop.ThrowIfCancellationRequested();
            var vertices=new PreviewVertex[count];
            for(int i=0;i<count;i++){
                var p=mesh[(start+i*positionStride)..];var t=mesh[(uv+i*stride+channels[13])..];
                vertices[i]=new(V(p),V(p[12..]),new(BitConverter.ToSingle(t),BitConverter.ToSingle(t[4..])));
            }
            // Some eye meshes include a second, closed facial surface in the same
            // draw. The visible layer has a zero third UV; the overlaid shell copies
            // UV0 there. Only separate complete, overlapping layers with these tags.
            bool[] shell=null;
            if(eyeLayers && mesh.Slice(header+32,4).SequenceEqual(new byte[]{1,20,0,2}) && stride>=28){
                shell=FacePreview.ShellVertices(vertices,mesh.Slice(uv,stride*count),stride);
            }
            var groupsOut=new int[n][];
            for(int i=0;i<n;i++){
                int d=groups+4+i*48,first=I(mesh,d),length=I(mesh,d+4);
                if(length<0 || length%3!=0 || first<0 || first%width!=0 || first+(long)width*length>size)return null;
                int baseVertex=I(mesh,d+12);
                if(baseVertex<0 || baseVertex>count)return null;
                var tri=new int[length];for(int j=0;j<length;j++){
                    var value=mesh[(at+4+first+width*j)..];
                    uint local=width==2?BitConverter.ToUInt16(value):BitConverter.ToUInt32(value);
                    if(local>=count-baseVertex)return null;
                    tri[j]=baseVertex+(int)local;
                }
                groupsOut[i]=shell==null?tri:FacePreview.VisibleTriangles(tri,shell);
            }
            return(vertices,groupsOut);
        }
        return null;
    }
}
