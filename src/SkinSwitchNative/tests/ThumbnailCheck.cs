using System.Diagnostics;
using SkinSwitchNative;

internal static class ThumbnailCheck {
    // Use a disposable library: opening the gallery writes any missing thumbnail files.
    internal static void Run(string game,string root) {
        Application.EnableVisualStyles();
        var library=new WardrobeLibrary(root);
        var time=Stopwatch.StartNew();
        using var window=new WardrobeWindow(library,game);
        var rows=WardrobeCheck.Descendants(window).OfType<ListView>().Single();
        int visibleAt=-1,allAt=-1;
        Exception failure=null;
        bool Ready(ListViewItem r)=>r.ImageIndex>0 || (r.ImageKey.Length>0 && r.ImageKey!="pending");
        using var clock=new System.Windows.Forms.Timer{Interval=16};
        window.Shown+=async (_,_)=>{
            try {
                var visible=rows.Items.Cast<ListViewItem>().Where(r=>r.Bounds.IntersectsWith(rows.ClientRectangle)).ToArray();
                var all=rows.Items.Cast<ListViewItem>().ToArray();
                if(visible.Length==0)throw new InvalidOperationException("No visible rows");
                void Sample(){
                    if(visibleAt<0 && visible.All(Ready))visibleAt=(int)time.ElapsedMilliseconds;
                    if(allAt<0 && all.All(Ready))allAt=(int)time.ElapsedMilliseconds;
                }
                clock.Tick+=(_,_)=>Sample();clock.Start();
                await window.PreviewsReady();Sample();
                if(allAt<0)throw new InvalidOperationException("Unfinished thumbnails");
                Console.WriteLine($"Visible {visible.Length}: {visibleAt} ms. All {all.Length}: {allAt} ms.");
            } catch(Exception e){failure=e;}
            finally{clock.Stop();window.Close();}
        };
        Application.Run(window);
        if(failure!=null)throw failure;
    }
}
