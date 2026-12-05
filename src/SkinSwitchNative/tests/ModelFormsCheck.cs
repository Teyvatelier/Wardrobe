using SkinSwitchNative;

internal static class ModelFormsCheck {
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    internal static void Run(string game,string file){
        var temp=Directory.CreateTempSubdirectory("wardrobe-model-forms-");
        try{
            var costume=CharacterCatalog.Current.Costumes.Single(c=>c.Id=="Vodyanitsa");
            var tail=costume.Components.Single(c=>c.Name=="Tail").Materials.First(m=>m.Kind=="Diffuse");
            var texture=Profile.ByName[tail.Slot];
            var recolours=new ImportLooks("Outfit",[new("blue.dds",texture,()=>Stream.Null),new("gold.dds",texture,()=>Stream.Null)]);
            Check(recolours.Current().Options.Single().Model.Forms==ModelForm.Water,"Loose base texture offered in the human form");
            var package=OutfitPackage.Capture(file,temp.FullName);
            using var input=new ImportSource(package.Path,null,game);
            using var session=new BuilderSession(package,"Vodyanitsa",null,null,null,null,game,new(Path.Combine(temp.FullName,"scratch")));
            using var dialog=new ImportDialog(input,session);
            var controls=WardrobeCheck.Descendants(dialog).ToArray();
            var human=controls.OfType<RadioButton>().Single(r=>r.Text=="Звичайна");
            var water=controls.OfType<RadioButton>().Single(r=>r.Text=="Водна");
            ComboBox[] Menus()=>WardrobeCheck.Descendants(dialog).OfType<ComboBox>().Where(c=>c.Tag is string).ToArray();
            var recipe=dialog.Recipe;
            string[] Names()=>Menus().Select(c=>c.AccessibleName).ToArray();
            human.Checked=true;var landNames=Names();
            water.Checked=true;var waterNames=Names();
            Check(recipe.Same(dialog.Recipe),"Navigation changed the install recipe");
            Console.WriteLine("Human: "+string.Join(" | ",landNames)+"\nWater: "+string.Join(" | ",waterNames));
            if(landNames.Contains("VodyanicaSkirt")){
                Check(!waterNames.Contains("VodyanicaSkirt") && !waterNames.Contains("VodyanicaBody") &&
                    waterNames.Contains("VodyanicaStockings") && landNames.Contains("VodyanicaStockings") &&
                    waterNames.Contains("VodyanicaMermaidTop") && !landNames.Contains("VodyanicaMermaidTop"),"Other form controls leaked into the editor");
                var edit=Menus().Single(b=>b.AccessibleName=="VodyanicaMermaidTop");
                int index=(edit.SelectedIndex+1)%edit.Items.Count;edit.SelectedIndex=index;
                var changed=dialog.Recipe;
                human.Checked=true;water.Checked=true;
                Check(changed.Same(dialog.Recipe) && Menus().Single(b=>b.AccessibleName=="VodyanicaMermaidTop").SelectedIndex==index,"Water choice lost");
                human.Checked=true;
                var skirt=Menus().Single(b=>b.AccessibleName=="VodyanicaSkirt");
                int landIndex=(skirt.SelectedIndex+1)%skirt.Items.Count;skirt.SelectedIndex=landIndex;
                changed=dialog.Recipe;
                var selector=session.Selector(input);var restored=changed.Resolve(selector);
                Check(changed.Same(LookRecipe.From(restored,restored.Items)),"Saved recipe did not reopen");
                Check(selector.ForForm(ModelForm.Human).Options.Single(o=>o.Caption=="VodyanicaSkirt").Index==landIndex &&
                    selector.ForForm(ModelForm.Water).Options.Single(o=>o.Caption=="VodyanicaMermaidTop").Index==index,"Other form edit lost on reopen");
            }
            var primary=session.Prepare(recipe,default,new Size(225,270),ModelForm.Human);
            using var first=primary.Picture;
            Check(first!=null,primary.Caption);
            var original=session.Prepared.Id;
            var alternate=session.Prepare(recipe,default,new Size(225,270),ModelForm.Water);
            using var second=alternate.Picture;
            Check(second!=null && session.Prepared.Id==original && session.PreparedRecipe.Same(recipe),"Browsing water replaced install result: "+alternate.Caption);
            var lower=PreviewScene.Load(session.Scratch,session.Prepared,game,default,form:ModelForm.Human);
            Check(lower.Parts.All(p=>p.Name is not ("Tail" or "TailDress")),"Tail in human pose");
            var upper=PreviewScene.Load(session.Scratch,session.Prepared,game,default,form:ModelForm.Water);
            Check(upper.Parts.All(p=>p.Name is not ("Dress" or "Ribbon02")),"Legs in water pose");
            Check(upper.Parts.Any(p=>p.Name=="Tail") && lower.Parts.Any(p=>p.Name=="Dress"),"A native lower body disappeared");
            static string Pixels(Bitmap bmp){using var ms=new MemoryStream();bmp.Save(ms,System.Drawing.Imaging.ImageFormat.Png);return Files.Hash(ms.ToArray());}
            Check(Pixels(first)!=Pixels(second),"Both forms rendered the same image");
            if(landNames.Contains("VodyanicaSkirt")){
                dialog.Show();
                void WaitForPreview(){
                    long deadline=Environment.TickCount64+90000;
                    while(!((Button)dialog.AcceptButton).Enabled && Environment.TickCount64<deadline){Application.DoEvents();Thread.Sleep(15);}
                    Check(((Button)dialog.AcceptButton).Enabled,"Editor did not finish rendering");
                }
                WaitForPreview();
                var stage=WardrobeCheck.Descendants(dialog).OfType<OutfitStage>().Single();
                using var a=stage.Thumbnail(new(100,105));var before=dialog.Recipe;
                water.PerformClick();WaitForPreview();using var b=stage.Thumbnail(new(100,105));
                Check(before.Same(dialog.Recipe) && Pixels(a)!=Pixels(b),"On-screen picker did not update the preview independently");
                var sidebar=Menus().First().Parent.Parent.Parent as ScrollableControl;
                Check(sidebar!=null && !sidebar.HorizontalScroll.Visible && water.Visible && human.Visible,"Hidden control or horizontal overflow");
                dialog.Hide();
            }
            Console.WriteLine("PASS "+Path.GetFileName(file));
        }finally{temp.Delete(true);}
    }
}
