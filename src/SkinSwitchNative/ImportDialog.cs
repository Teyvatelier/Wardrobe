using System.Drawing;

namespace SkinSwitchNative;

internal sealed partial class ImportDialog : Form {
    readonly ImportSource source;
    readonly ImportLooks looks;
    readonly TextBox name=new(){Dock=DockStyle.Top,AccessibleName=Locale.Text("importDialog.NameInWardrobe")};
    readonly Label character=new(){AutoSize=true,Font=new Font("Segoe UI",15,FontStyle.Bold),Margin=new Padding(0,0,0,10)};
    readonly TableLayoutPanel variants=Column();
    readonly Label summary=new(){AutoSize=true,Margin=new Padding(0,8,0,6)};
    readonly WardrobeButton add=WardrobeWindow.Button(Locale.Text("importDialog.AddToWardrobe"));
    readonly LinkLabel edit=new(){Text=Locale.Text("importDialog.OutfitContents"),AutoSize=true,Margin=new Padding(0,5,0,8)};
    readonly bool hasVariants;
    readonly ModelForms modelForms;
    ModelForm previewForm=ModelForm.Human;
    LookOption[] displayed=[];
    readonly Dictionary<string,(Label Caption,ComboBox Box)> variantRows=new();
    readonly Label sharedFormNote=new(){Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false,Margin=new Padding(0,0,0,7)};
    LookSelection look;
    List<Choice> chosen;
    bool refreshing,reportFirst;
    internal string SkinTitle=>name.Text.Trim();
    internal List<Choice> Chosen=>chosen.ToList();

    static TableLayoutPanel Column()=>new(){
        Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,
        GrowStyle=TableLayoutPanelGrowStyle.AddRows,Margin=Padding.Empty,Padding=Padding.Empty};
    static Label Caption(string text)=>new(){Text=text,AutoSize=true,Margin=new Padding(0,3,0,4),UseMnemonic=false};

    internal ImportDialog(ImportSource input,BuilderSession session=null,Func<string,LookRecipe,SavedLook[],Task> saveLooks=null,bool active=false,OutfitStage sharedStage=null) {
        embedded=sharedStage!=null;preview=sharedStage??(session==null?null:new OutfitStage());
        source=input;builder=session;persistLooks=saveLooks;
        looks=session==null?new(input.Title,input.Choices):session.Selector(input);
        if(session!=null){
            var recipe=session.Initial??LookRecipe.Default;
            looks.Restore(recipe.Options);omitted=recipe.Omitted;
            name.Text=session.Card?.Title??session.Package.Title;
            imported=session.Card!=null;
            saved.AddRange(session.Card?.Saved??[]);
        }
        var initial=looks.Current();
        modelForms=session==null?null:ModelForms.For(initial.Character);
        previewForm=initial.SelectedForm;
        hasVariants=initial.Options.Any(o=>o.Labels.Length>1 && (modelForms==null || o.Model?.Switch==null)) ||
            modelForms!=null && initial.Options.Any(o=>o.Model?.Switch!=null) &&
            looks.ForForm(previewForm==ModelForm.Human?ModelForm.Water:ModelForm.Human).Options.Any(o=>o.Labels.Length>1 && o.Model?.Switch==null);
        Text=Locale.Text("importDialog.AddSkin");Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new Size(510,330);MinimumSize=new Size(400,310);
        var cancel=WardrobeWindow.Button(Locale.Text("importDialog.Cancel"));cancel.DialogResult=DialogResult.Cancel;
        add.BackColor=Color.FromArgb(249,227,181);add.DialogResult=DialogResult.OK;
        if(imported)add.Text=active?Locale.Text("importDialog.ApplyInGame"):Locale.Text("importDialog.SaveChanges");
        if(session==null){
            var body=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(18,12,18,4)};
            var fields=Column();fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            fields.Controls.Add(character);fields.Controls.Add(variants);
            fields.Controls.Add(Caption(Locale.Text("importDialog.OutfitNameInWardrobe")));fields.Controls.Add(name);
            fields.Controls.Add(summary);fields.Controls.Add(edit);body.Controls.Add(fields);
            var footer=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(10,4,10,8),WrapContents=false};
            footer.Controls.Add(add);footer.Controls.Add(cancel);Controls.Add(body);Controls.Add(footer);
            body.ClientSizeChanged+=(_,_)=>summary.MaximumSize=new Size(Math.Max(200,body.ClientSize.Width-54),0);
        }else BuildEditor(cancel);
        AcceptButton=add;CancelButton=cancel;
        name.TextChanged+=(_,_)=>EnableSave();
        edit.LinkClicked+=(_,_)=>{
            using var dialog=new OutfitPartsDialog(look.Items,chosen,source.Omitted(chosen).Select(f=>Locale.Text("report.detail",f,source.Reason(f))).ToList(),source.Backups,summary.Text,reportFirst);
            if(dialog.ShowDialog(TopLevelControl??this)!=DialogResult.OK)return;
            if(chosen.SequenceEqual(dialog.Chosen))return;
            chosen=dialog.Chosen;omitted=LookRecipe.From(look,chosen).Omitted;Describe();
        };
        RefreshLook(selection:initial);
        ActiveControl=(Control)variants.Controls.OfType<ComboBox>().FirstOrDefault()??add;
    }

    void RefreshLook(ComboBox edited=null,LookSelection selection=null) {
        var previous=look;
        look=selection??looks.Current();chosen=look.Items.Where(c=>!omitted.Contains(c.Slot.Name)).ToList();
        if(builder==null && (previous==null || name.Text==previous.Title))name.Text=look.Title;
        character.Text=Files.Label(look.Character);
        var visible=modelForms!=null && look.Options.Any(o=>o.Model?.Switch!=null) && previewForm!=look.SelectedForm?looks.ForForm(previewForm):look;
        var options=visible.Options.Where(o=>o.Labels.Length>1 && (modelForms==null || o.Model?.Switch==null &&
            ((o.Model?.Forms??ModelForm.Both)&previewForm)!=0)).ToArray();
        displayed=options;
        bool dynamic=look.Options.Any(o=>o.Model?.Switch!=null) && visible.Options.Any(o=>o.Model is {SharedMesh:true,Forms:not ModelForm.Both});
        sharedFormNote.Visible=modelForms!=null && (dynamic || options.Length==0);
        sharedFormNote.Text=dynamic?Locale.Text("importDialog.TheGameWillUseTheFormForThe", (look.SelectedForm==ModelForm.Water?Locale.Text("importDialog.Aquatic"):Locale.Text("importDialog.Standard"))):Locale.Text("importDialog.ThisFormHasNoSeparateSettings");
        var next=edited==null?null:options.FirstOrDefault(o=>Equals(o.Key,edited.Tag));
        if(edited?.IsHandleCreated==true && (next==null || !edited.Items.Cast<string>().SequenceEqual(next.Labels))){
            // A self-changing selector can still be dispatching input through its native list.
            // Finish the close notification before touching that list; a newer selection wins.
            void PostUpdate(){
                if(!IsHandleCreated || Disposing || IsDisposed)return;
                BeginInvoke((Action)(()=>{if(!IsDisposed && !closing && displayed==options)UpdateVariantRows();}));
            }
            void Closed(object sender,EventArgs e){edited.DropDownClosed-=Closed;PostUpdate();}
            if(edited.DroppedDown)edited.DropDownClosed+=Closed;
            else PostUpdate();
        }else UpdateVariantRows();
        Describe();
    }
    void UpdateVariantRows(){
        refreshing=true;variants.SuspendLayout();
        try{
            var keys=displayed.Select(o=>o.Key).ToHashSet();
            foreach(var key in variantRows.Keys.Where(k=>!keys.Contains(k)).ToArray()){
                var row=variantRows[key];variantRows.Remove(key);
                row.Box.Dispose();row.Caption.Dispose();
            }
            for(int i=0;i<displayed.Length;i++){
                var option=displayed[i];
                if(!variantRows.TryGetValue(option.Key,out var row)){
                    row=(Caption(option.Caption),new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,
                        Tag=option.Key,Margin=new Padding(0,0,0,7)});
                    variantRows.Add(option.Key,row);
                    row.Box.DropDown+=VariantDropDown;
                    row.Box.SelectedIndexChanged+=VariantChanged;
                    variants.Controls.Add(row.Caption,0,2*i);variants.Controls.Add(row.Box,0,2*i+1);
                }else if(variants.GetRow(row.Box)!=2*i+1){
                    variants.SetRow(row.Caption,2*i);variants.SetRow(row.Box,2*i+1);
                }
                row.Caption.Text=row.Box.AccessibleName=option.Caption;
                row.Box.TabIndex=i;
                if(!row.Box.Items.Cast<string>().SequenceEqual(option.Labels)){
                    row.Box.Items.Clear();row.Box.Items.AddRange(option.Labels);
                }
                if(row.Box.SelectedIndex!=option.Index)row.Box.SelectedIndex=option.Index;
            }
        }finally{variants.ResumeLayout(true);refreshing=false;}
        variants.Visible=displayed.Length>0;
    }
    void VariantDropDown(object sender,EventArgs e){
        var box=(ComboBox)sender;
        int width=box.Items.Cast<string>().Max(s=>TextRenderer.MeasureText(s,box.Font,Size.Empty,TextFormatFlags.NoPrefix).Width);
        box.DropDownWidth=Math.Min(Screen.FromControl(box).WorkingArea.Width,Math.Max(box.Width,width+SystemInformation.VerticalScrollBarWidth+12));
    }
    void VariantChanged(object sender,EventArgs e){
        var box=(ComboBox)sender;
        if(refreshing || closing || box.SelectedIndex<0)return;
        var active=displayed.FirstOrDefault(o=>Equals(o.Key,box.Tag));
        if(active==null || !box.Items.Cast<string>().SequenceEqual(active.Labels))return;
        if(modelForms!=null && active.Model is {SharedMesh:true,Forms:not ModelForm.Both})
            foreach(var marker in look.Options.Where(o=>o.Model?.Switch!=null))looks.Select(marker.Key,marker.Model.Switch.Row(previewForm));
        looks.Select(active.Key,box.SelectedIndex);RefreshLook(box);
    }
    void Describe() {
        bool shape=chosen.Any(c=>c.Parts!=null),surface=chosen.Any(c=>c.Parts==null);
        var text=new List<string>();
        if(look.Error!=null)text.Add(look.Error);
        bool verticalOffset=chosen.Any(c=>c.Parts?.Any(p=>p.UsesVerticalOffset)==true);
        bool texturesOnly=source.Geometry && !look.Items.Any(c=>c.Parts!=null);
        if(shape)text.Add(surface?Locale.Text("importDialog.ThisOutfitChangesTheCharacterS3DModel"):Locale.Text("importDialog.ThisOutfitChangesTheShapeOfThe3D"));
        else if(look.Error==null)text.Add(texturesOnly?
            Locale.Text("importDialog.OnlyTexturesAreAvailableForThisModelThey"):Locale.Text("importDialog.TheseTexturesChangeTheAppearanceOfTheOriginal"));
        var hidden=chosen.SelectMany(c=>c.Parts??[]).Where(p=>p.Hidden).Select(p=>p.Layout.Name).Distinct().ToArray();
        if(hidden.Length>0)text.Add(Locale.Text("importDialog.TheAuthorHidesThesePartsOfTheOriginal", string.Join(", ",hidden)));
        if(!shape && source.MissingPositionCharacters.Contains(look.Character))
            text.Add(Locale.Text("importDialog.TheModConfigurationDoesNotIdentifyAUnique"));
        if(chosen.Any(c=>c.Parts?.Any(p=>p.Positions.UpdatedDuringPlay)==true))
            text.Add(Locale.Text("importDialog.WardrobeWillUseTheInitialModelShapeScripted"));
        else if(source.SwitchingCharacters.Contains(look.Character))text.Add(look.Options.Count==0?
            Locale.Text("importDialog.ThisModChangesResourcesDuringGameplayTheInitial"):
            Locale.Text("importDialog.WardrobeWillAssembleTheSelectedLookTheAuthor"));
        if(chosen.Any(c=>c.Slot.Binding?.FormCopy==true))
            text.Add(Locale.Text("importDialog.TheGameWillSwitchThisOutfitSTextures"));
        else if(FormProfile.For(look.Character,chosen.Select(c=>c.Slot.Name)).Any())
            text.Add(Locale.Text("importDialog.WardrobeWillKeepTheSkinSTexturesWhen"));
        if(shape && source.UnmappedHides.Contains(look.Character))
            text.Add(Locale.Text("importDialog.TheModHidesIndividualModelPartsSomeMay"));
        if(chosen.Any(c=>c.Parts?.Any(p=>p.Hides is {Length:>0})==true))
            text.Add(Locale.Text("importDialog.WardrobeWillMatchTheOriginalPartsHiddenBy"));
        if(source.UnsupportedDrawCharacters.Contains(look.Character))text.Add(Locale.Text("importDialog.PartOfTheModelUsesDrawCommandsThat"));
        if(source.IncompletePresetCharacters.Contains(look.Character))text.Add(Locale.Text("importDialog.WardrobeSkippedVariantsItCouldNotAssembleFrom"));
        if(verticalOffset)text.Add(Locale.Text("importDialog.TheModAdjustsHeightAboveTheGroundDuring"));
        if(source.MaterialConflictCharacters.Contains(look.Character))text.Add(Locale.Text("importDialog.TheModAssignsDifferentTexturesToTheSame"));
        int omitted=source.Omitted(chosen).Count;
        if(omitted>0)text.Add(Locale.Text("importDialog.TexturesSkippedTheImportReportListsTheReason", omitted));
        text.AddRange(source.Notices);
        summary.Text=string.Join("\n",text);
        reportFirst=omitted>0 || source.Notices.Count>0 || texturesOnly || verticalOffset ||
            source.UnsupportedDrawCharacters.Contains(look.Character) || source.IncompletePresetCharacters.Contains(look.Character) ||
            source.MaterialConflictCharacters.Contains(look.Character) || (shape && source.UnmappedHides.Contains(look.Character));
        edit.Visible=builder!=null || look.Items.Count>1 || source.Other.Count>0 || source.Backups.Count>0;
        if(builder!=null){
            edit.Text=omitted>0?Locale.Text("importDialog.SkippedTexturesReport", omitted):texturesOnly?Locale.Text("importDialog.TexturesOnlyReport"):reportFirst?Locale.Text("importDialog.ImportNotesReport"):Locale.Text("importDialog.ContentsAndReport");
            if(hasVariants){SelectMatchingFavorite();favoriteStatus.Visible=false;}
            if(Visible)QueuePreview();
        }
        EnableSave();
    }
}

internal sealed class OutfitPartsDialog : Form {
    internal static TextBox ReportBody(string text){
        var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            BackColor=Color.White,Text=text.ReplaceLineEndings(Environment.NewLine),AccessibleName=Locale.Text("importDialog.ImportReport")};
        body.Select(0,0);
        return body;
    }
    readonly CheckedListBox items=new(){Dock=DockStyle.Fill,CheckOnClick=true,HorizontalScrollbar=true,IntegralHeight=false};
    readonly List<Choice> available;
    internal List<Choice> Chosen=>items.CheckedIndices.Cast<int>().Select(i=>available[i]).ToList();
    internal OutfitPartsDialog(List<Choice> options,List<Choice> selected,List<string> omitted,List<string> backups,string summary,bool notices=false){
        available=options;Text=Locale.Text("importDialog.ContentsAndImportReport");Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
        Size=new Size(565,390);MinimumSize=new Size(430,300);Padding=new Padding(12);AutoScaleMode=AutoScaleMode.Dpi;
        foreach(var c in options){
            string names=c.Parts==null?c.Name:string.Join(" + ",c.Parts.Select(p=>p.Positions.DisplayName).Distinct(StringComparer.Ordinal));
            items.Items.Add(names,selected.Contains(c));
        }
        var footer=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft};
        var done=WardrobeWindow.Button(Locale.Text("importDialog.ApplyChanges"));done.DialogResult=DialogResult.OK;done.Visible=false;
        var cancel=WardrobeWindow.Button(Locale.Text("importDialog.Close"));cancel.DialogResult=DialogResult.Cancel;
        items.ItemCheck+=(_,e)=>{
            var next=items.CheckedIndices.Cast<int>().ToHashSet();
            if(e.NewValue==CheckState.Checked)next.Add(e.Index);else next.Remove(e.Index);
            bool changed=!next.SetEquals(options.Select((c,i)=>(c,i)).Where(x=>selected.Contains(x.c)).Select(x=>x.i));
            done.Visible=changed;done.Enabled=next.Count>0;cancel.Text=changed?Locale.Text("importDialog.Cancel"):Locale.Text("importDialog.Close");AcceptButton=changed?done:cancel;
        };
        footer.Controls.Add(done);footer.Controls.Add(cancel);
        var tabs=new TabControl{Dock=DockStyle.Fill};
        var parts=new TabPage(Locale.Text("importDialog.OutfitContents2"));parts.Controls.Add(items);tabs.TabPages.Add(parts);
        var lines=new List<string>{summary};
        if(omitted.Count>0){lines.Add("");lines.Add(Locale.Text("importDialog.SkippedTextures"));lines.AddRange(omitted);}
        if(backups.Count>0){lines.Add("");lines.Add(Locale.Text("importDialog.TextureBackups"));lines.AddRange(backups);}
        var report=new TabPage(Locale.Text("importDialog.ImportReport"));tabs.TabPages.Add(report);
        report.Controls.Add(ReportBody(string.Join("\n",lines)));
        if(omitted.Count>0 || notices)tabs.SelectedTab=report;
        Controls.Add(tabs);
        Controls.Add(footer);AcceptButton=cancel;CancelButton=cancel;
        if(tabs.SelectedTab==report)ActiveControl=cancel;
    }
}
