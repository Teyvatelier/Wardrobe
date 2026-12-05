using System.Runtime.InteropServices;
using SkinSwitchNative;

internal static class DependentMenuCheck {
    [StructLayout(LayoutKind.Sequential)]
    struct ComboInfo {
        public int Size;
        public Rectangle Item,Button;
        public int ButtonState;
        public nint Combo,Edit,List;
    }
    [DllImport("user32.dll")] static extern bool GetComboBoxInfo(nint hwnd,ref ComboInfo info);
    [DllImport("user32.dll")] static extern nint SendMessageW(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern nint GetItemRect(nint hwnd,uint msg,nint wp,out Rectangle rect);
    static void Check(bool value,string error){if(!value)throw new InvalidDataException(error);}

    internal static void Run(string game,string archive,string caption){
        var scratch=Directory.CreateTempSubdirectory("wardrobe-dependent-menu-");
        try{
            using var input=new ImportSource(archive,gameRoot:game);
            var character=input.Choices.Select(c=>c.Slot.Character).Distinct().Single();
            var package=new OutfitPackage(archive,input.Title,"");
            using var session=new BuilderSession(package,character,null,null,null,null,game,new(scratch.FullName));
            using var dialog=new ImportDialog(input,session){StartPosition=FormStartPosition.Manual,Location=new(-12000,-12000),ShowInTaskbar=false,Opacity=0};
            CheckDialog(input,dialog,session,caption);
        }finally{scratch.Delete(true);}
    }
    static void CheckDialog(ImportSource input,ImportDialog dialog,BuilderSession session,string caption){
        var reference=new ImportLooks(input.Title,input.Choices);
        dialog.Show();
        Application.DoEvents();
        void WaitForPreview(){
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(!((Button)dialog.AcceptButton).Enabled && elapsed.Elapsed<TimeSpan.FromSeconds(90)){
                Application.DoEvents();Thread.Sleep(15);
            }
            Check(((Button)dialog.AcceptButton).Enabled && dialog.Recipe.Same(session.PreparedRecipe) &&
                session.Prepared!=null && !dialog.Stage.AccessibleDescription.Contains("недоступне"),"Failed preview — "+dialog.Stage.AccessibleDescription);
        }
        ComboBox[] Boxes()=>WardrobeCheck.Descendants(dialog).OfType<ComboBox>().ToArray();
        var box=Boxes().Single(c=>c.AccessibleName==caption);
        var key=(string)box.Tag;
        var handle=box.Handle;
        int initial=box.SelectedIndex,other=initial==0?1:initial-1;
        void Verify(int row){
            Application.DoEvents();
            Check(!box.IsDisposed && box.Handle==handle,"The selector handling the input lost its native window");
            reference.Select(key,row);
            var expected=reference.Current();
            var options=expected.Options.Where(o=>o.Labels.Length>1).ToArray();
            var visible=Boxes().OrderBy(c=>((TableLayoutPanel)c.Parent).GetPositionFromControl(c).Row).ToArray();
            Check(options.Length==visible.Length && expected.Error==null && dialog.Chosen.Any(c=>c.Parts!=null),"Incomplete outfit or dependent controls");
            for(int i=0;i<options.Length;i++)
                Check(Equals(visible[i].Tag,options[i].Key) && visible[i].SelectedIndex==options[i].Index &&
                    visible[i].Items.Cast<string>().SequenceEqual(options[i].Labels),"Wrong dependency or selection at "+i);
            Check(dialog.Recipe.Options[key]==row,"Changed selection was not retained");
        }
        var before=Boxes().Select(c=>c.Tag).ToHashSet();
        box.SelectedIndex=other;
        Verify(other);
        WaitForPreview();
        Check(!before.SetEquals(Boxes().Select(c=>c.Tag)),"Fixture must change which dependent selectors are shown");
        box.Focus();
        const uint keyDown=0x100,keyUp=0x101;
        int arrow=initial<other?0x26:0x28;
        SendMessageW(handle,keyDown,arrow,0);SendMessageW(handle,keyUp,arrow,0);
        Verify(initial);
        foreach(int row in new[]{other,initial,other,initial}){
            box.DroppedDown=true;
            Application.DoEvents();
            var info=new ComboInfo{Size=Marshal.SizeOf<ComboInfo>()};
            Check(GetComboBoxInfo(handle,ref info) && info.List!=0,"Native drop-down did not open");
            Check(GetItemRect(info.List,0x198,row,out var bounds)!=-1,"Missing native list row");
            // LB_GETITEMRECT writes left/top/right/bottom into four integers.
            nint point=(bounds.X+3)|((bounds.Y+3)<<16);
            SendMessageW(info.List,0x201,1,point);SendMessageW(info.List,0x202,0,point);
            Check(!box.DroppedDown,"Click did not commit the drop-down selection");
            Verify(row);
        }
        WaitForPreview();
        Console.WriteLine("PASS dependent selectors, both previews, retained recipe, keyboard and four native mouse commits");
    }
}
