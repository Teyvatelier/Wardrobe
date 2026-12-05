using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SkinSwitchNative;

internal static class VariantSurfaceCheck {
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    internal static void Run(string game,string colors,string adventure) {
        var root=Directory.CreateTempSubdirectory("wardrobe-surfaces-").FullName;
        try {
            var shelf=new WardrobeLibrary(root);
            foreach(string path in new[]{colors,adventure}){
                using var source=new ImportSource(path);
                var choices=new ImportLooks(source.Title,source.Choices);
                var looks=choices.All().ToArray();
                if(path==colors){
                    Check(choices.Current().Title=="Lavender" && looks.Select(v=>v.Title).SequenceEqual(new[]{"Lavender","Cinnamon"}),"The author's color cycle is incomplete");
                    foreach(var look in looks)Check(look.Items.Single(c=>c.Slot.Name.EndsWith("Body_Diffuse")).Name==look.Title+"HuTaoBodyDiffuse.dds","An unused DDS replaced the selected color");
                    Check(source.Choices.All(c=>c.Name!="HuTaoBodyDiffuse.dds"),"Spare texture exposed as an outfit");
                } else Check(looks.Length==10,"Lost a numbered outfit");
                var front=new Dictionary<string,int[]>();var back=new Dictionary<string,int[]>();
                var thumbs=new Dictionary<string,string>();
                var paired=new Dictionary<string,PreviewScene>();
                foreach(var look in looks){
                    var skin=shelf.Import(game,look.Title,look.Items,true).skin;
                    var scene=PreviewScene.Load(shelf,skin,game,default);
                    Check(scene.Parts.Where(p=>p.Name=="Body").All(p=>p.LightMap!=null),"Body material lost its light map");
                    if(look.Title is "4.UnderwearOnly" or "8.UnderwearOnly")paired.Add(look.Title,scene);
                    using var f=OutfitRenderer.Render(scene,448,512,0,false,default);
                    using var b=OutfitRenderer.Render(scene,448,512,180,false,default);
                    front[look.Title]=Pixels(f);back[look.Title]=Pixels(b);
                    using var thumb=OutfitRenderer.Thumbnail(f,new Size(70,86));using var stream=new MemoryStream();
                    thumb.Save(stream,ImageFormat.Png);thumbs[look.Title]=Files.Hash(stream.ToArray());
                }
                Console.WriteLine(Path.GetFileName(path)+" gallery thumbnails "+thumbs.Values.Distinct().Count()+"/"+looks.Length);
                for(int i=0;i<looks.Length;i++)for(int j=i+1;j<looks.Length;j++){
                    string a=looks[i].Title,b=looks[j].Title;
                    int Diff(int[] x,int[] y)=>x.Where((p,k)=>p!=y[k]).Count();
                    int f=Diff(front[a],front[b]),r=Diff(back[a],back[b]);
                    if(path==colors || f<1000 || thumbs[a]==thumbs[b])Console.WriteLine($"{a} / {b}: {f} front pixels, {r} rear pixels");
                    if(!(paired.ContainsKey(a) && paired.ContainsKey(b)))Check(f+r>0,"Indistinguishable from both sides: "+a+" / "+b);
                    if(path==colors)Check(f>1500 && r>1500,"Color options are nearly identical");
                }
                if(paired.Count==2){
                    var a=paired["4.UnderwearOnly"];var b=paired["8.UnderwearOnly"];
                    var pa=a.Parts.Last(p=>p.Name=="Body");var pb=b.Parts.Last(p=>p.Name=="Body");
                    int different=pa.LightMap.Pixels.Where((p,i)=>p!=pb.LightMap.Pixels[i]).Count();
                    Check(different>0,"Different light maps were loaded from the same resource");
                    int matched=0;
                    for(int angle=0;angle<360;angle+=45){
                        using var aView=OutfitRenderer.Render(a,448,512,angle,false,default);
                        using var bView=OutfitRenderer.Render(b,448,512,angle,false,default);
                        if(Pixels(aView).SequenceEqual(Pixels(bView)))matched++;
                    }
                    Console.WriteLine($"4 / 8: {different} changed light-map texels; {matched}/8 identical views");
                }
            }
        }finally{Directory.Delete(root,true);}
    }
    static int[] Pixels(Bitmap image){
        var data=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{var bytes=new int[image.Width*image.Height];Marshal.Copy(data.Scan0,bytes,0,bytes.Length);return bytes;}
        finally{image.UnlockBits(data);}
    }
}
