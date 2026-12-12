using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

sealed class RadioControlPanel : Form {
    readonly Process game;
    readonly MemoryMappedViewAccessor controls, metadata, spatial;
    readonly TrackBar progress = new TrackBar {Maximum=1000, TickStyle=TickStyle.None, Dock=DockStyle.Fill,
        AccessibleName="Track position"};
    readonly TrackBar volume = new TrackBar {Maximum=100, TickStyle=TickStyle.None, Dock=DockStyle.Fill,
        AccessibleName="Radio volume"};
    readonly Label title = new Label {Dock=DockStyle.Fill, AutoEllipsis=true};
    readonly Label timing = new Label {Dock=DockStyle.Fill};
    readonly ComboBox source = new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList, Dock=DockStyle.Fill,
        AccessibleName="Playback source"};
    readonly ComboBox language = new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList, Dock=DockStyle.Fill};
    readonly Button play = new Button {AutoSize=true};
    readonly Button previous = new Button {AutoSize=true};
    readonly Button next = new Button {AutoSize=true};
    readonly Label volumeLabel = new Label {Dock=DockStyle.Fill};
    readonly CheckBox shuffle = new CheckBox {Text="Shuffle", AutoSize=true};
    readonly CheckBox clock = new CheckBox {Text="Keep radio clock running", AutoSize=true};
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer {Interval=200};
    static readonly Dictionary<string, string[]> translations = LoadTranslations();
    static readonly string[] sourceKeys = {"Spotify","Local music","YouTube library","Plex library"};
    bool updating, dragging;

    RadioControlPanel(Process game, MemoryMappedViewAccessor controls, MemoryMappedViewAccessor metadata,
                      MemoryMappedViewAccessor spatial) {
        this.game=game;
        this.controls=controls;
        this.metadata=metadata;
        this.spatial=spatial;
        Text="Spotify Radio Bridge";
        ClientSize=new Size(625,340);
        MinimumSize=new Size(605,380);
        Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill, ColumnCount=1, Padding=new Padding(14)};
        Controls.Add(layout);
        var selectors = new TableLayoutPanel {ColumnCount=2, RowCount=1, Dock=DockStyle.Fill, Margin=Padding.Empty};
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        selectors.Controls.Add(source,0,0);
        selectors.Controls.Add(language,1,0);
        language.Items.AddRange(translations["Language"]);
        language.SelectionChangeCommitted+=(sender,e)=>Translate();
        language.SelectedIndex=0;
        Add(layout,selectors,34);
        Add(layout,title,28);
        Add(layout,progress,42);
        Add(layout,timing,24);
        Add(layout,Row(previous,play,next,shuffle,clock),66);
        Add(layout,volumeLabel,24);
        Add(layout,volume,40);
        previous.Click+=(sender,e)=>Change(12,false);
        next.Click+=(sender,e)=>Change(8,false);
        play.Click+=(sender,e)=>Change(0,true);
        shuffle.Click+=(sender,e)=>Change(40,true);
        clock.Click+=(sender,e)=>Change(44,true);
        source.SelectionChangeCommitted+=(sender,e)=>controls.Write(64,source.SelectedIndex);
        volume.Scroll+=(sender,e)=> { if(!updating) controls.Write(4,volume.Value); };
        progress.MouseDown+=(sender,e)=>dragging=true;
        progress.MouseUp+=(sender,e)=> {dragging=false; Seek();};
        progress.KeyUp+=(sender,e)=> {
            if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Right || e.KeyCode==Keys.Home || e.KeyCode==Keys.End ||
               e.KeyCode==Keys.PageDown || e.KeyCode==Keys.PageUp) Seek();
        };
        refresh.Tick+=(sender,e)=>UpdateView();
        FormClosed+=(sender,e)=>refresh.Dispose();
        Translate();
        refresh.Start();
    }

    static Dictionary<string, string[]> LoadTranslations() {
        var result = new Dictionary<string, string[]>();
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Radio.PanelLocales"))
        using (var reader = new StreamReader(stream, Encoding.UTF8)) {
            for (string line; (line = reader.ReadLine()) != null;) {
                if (line.Length == 0) continue;
                var fields = line.Split('\t');
                if (fields.Length != 12) throw new InvalidDataException("Invalid radio panel translation row.");
                var values = new string[11];
                Array.Copy(fields, 1, values, 0, values.Length);
                result.Add(fields[0], values);
            }
        }
        return result;
    }

    string T(string english) {
        string[] translated;
        return translations.TryGetValue(english, out translated) ? translated[language.SelectedIndex] : english;
    }

    void Translate() {
        Text = T("Spotify Radio Bridge");
        volume.AccessibleName = volumeLabel.Text = T("Radio volume");
        progress.AccessibleName = T("Track position");
        source.AccessibleName = T("Playback source");
        language.AccessibleName = translations["Language"][language.SelectedIndex];
        previous.Text = T("Previous");
        next.Text = T("Next");
        shuffle.Text = T("Shuffle");
        clock.Text = T("Keep radio clock running");
        source.BeginUpdate();
        source.Items.Clear();
        foreach (var key in sourceKeys) source.Items.Add(T(key));
        source.EndUpdate();
        UpdateView();
    }

    static FlowLayoutPanel Row(params Control[] controls) {
        var row=new FlowLayoutPanel {Dock=DockStyle.Fill, Margin=Padding.Empty};
        row.Controls.AddRange(controls);
        return row;
    }

    static void Add(TableLayoutPanel layout, Control control, int height) {
        int row=layout.RowCount++;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        layout.Controls.Add(control,0,row);
    }

    unsafe void Change(int offset, bool toggle) {
        if (controls.ReadInt32(60)<0) return;
        byte* memory=null;
        var handle=controls.SafeMemoryMappedViewHandle;
        handle.AcquirePointer(ref memory);
        try {
            int* target=(int*)(memory+controls.PointerOffset+offset);
            if (!toggle) Interlocked.Increment(ref *target);
            else {
                int before;
                do { before=Volatile.Read(ref *target); }
                while (Interlocked.CompareExchange(ref *target,before^1,before)!=before);
            }
        } finally { handle.ReleasePointer(); }
    }

    void Seek() {
        var duration=controls.ReadInt64(32);
        if(duration<=0) return;
        controls.Write(48,(long)(duration * (progress.Value / 1000.0)));
        Change(56,false);
    }

    string ReadText(int offset,int count) {
        if(count<=0 || count>=192) return "";
        var bytes=new byte[count];
        metadata.ReadArray(offset,bytes,0,count);
        return Encoding.UTF8.GetString(bytes);
    }

    static string TimeLabel(long milliseconds) {
        var seconds=milliseconds/1000;
        return String.Format("{0}:{1:D2}",seconds/60,seconds%60);
    }

    void UpdateView() {
        if(game.HasExited) {Close(); return;}
        updating=true;
        try {
            var active=controls.ReadInt32(60);
            var local=active>0;
            var desired=Math.Max(0,Math.Min(source.Items.Count-1,controls.ReadInt32(64)));
            if (!source.DroppedDown && source.SelectedIndex!=desired) source.SelectedIndex=desired;
            var label=active==-2 ? T("Source unavailable. Try another source.") : active<0
                ? T("Switching radio source…") : source.Items[Math.Min(active,source.Items.Count-1)].ToString();
            var sequence=metadata.ReadInt32(16);
            if ((sequence&1)==0) {
                Thread.MemoryBarrier();
                string track=ReadText(32,metadata.ReadInt32(20));
                string artist=ReadText(224,metadata.ReadInt32(24));
                Thread.MemoryBarrier();
                if(sequence==metadata.ReadInt32(16))
                    title.Text=active<0 || track.Length==0 ? label : track+(artist.Length==0 ? "" : " — "+artist);
            }
            var duration=controls.ReadInt64(32);
            var position=Math.Max(0,Math.Min(controls.ReadInt64(24),duration));
            timing.Text=duration>0 ? TimeLabel(position)+" / "+TimeLabel(duration) : T("Tune to the station to see track timing.");
            progress.Enabled=duration>0;
            if(!dragging) progress.Value=duration>0 ? (int)(1000.0*position/duration) : 0;
            volume.Enabled=local || spatial.ReadInt32(20)!=2;
            volume.Value=Math.Max(0,Math.Min(100,controls.ReadInt32(4)));
            shuffle.Enabled=clock.Enabled=local;
            shuffle.Checked=controls.ReadInt32(40)!=0;
            clock.Checked=controls.ReadInt32(44)!=0;
            play.Text=controls.ReadInt32(0)!=0 ? T("Play") : T("Pause");
        } finally {updating=false;}
    }

    static MemoryMappedViewAccessor Open(string name, int bytes, MemoryMappedFileAccess access) {
        var rights=access==MemoryMappedFileAccess.Read ? MemoryMappedFileRights.Read : MemoryMappedFileRights.ReadWrite;
        using(var map=MemoryMappedFile.OpenExisting(name,rights)) return map.CreateViewAccessor(0,bytes,access);
    }

    static int SelfTest() {
        using (var process = Process.GetCurrentProcess())
        using (var commands = MemoryMappedFile.CreateNew(null, 72))
        using (var tags = MemoryMappedFile.CreateNew(null, 416))
        using (var sound = MemoryMappedFile.CreateNew(null, 32))
        using (var controls = commands.CreateViewAccessor())
        using (var metadata = tags.CreateViewAccessor())
        using (var spatial = sound.CreateViewAccessor())
        using (var panel = new RadioControlPanel(process, controls, metadata, spatial)) {
            if (panel.language.SelectedIndex != 0 || panel.Text != "Spotify Radio Bridge" ||
                panel.language.Items.Count != 11 || panel.source.Items.Count != 4) return 10;
            for (int index = 0; index < panel.language.Items.Count; index++) {
                panel.language.SelectedIndex = index;
                controls.Write(60, 3);
                controls.Write(64, 3);
                panel.Translate();
                if (panel.source.SelectedIndex != 3 || panel.title.Text != translations["Plex library"][index] ||
                    panel.play.Text != translations["Pause"][index]) return 11;
            }
        }
        return 0;
    }

    [STAThread]
    static int Main(string[] args) {
        if (args.Length == 1 && args[0] == "--self-test") return SelfTest();
        int pid;
        if(args.Length!=1 || !Int32.TryParse(args[0],out pid) || pid<=0) return 2;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try {
            bool first;
            using(var instance=new Mutex(true,@"Local\JaxeRadioPanel-"+pid,out first)) {
                if(!first) return 0;
                using(var game=Process.GetProcessById(pid))
                using(var controls=Open(@"Local\JaxeRadioControls-"+pid,72,MemoryMappedFileAccess.ReadWrite))
                using(var metadata=Open(@"Local\LarpSpotifyRadio-"+pid,416,MemoryMappedFileAccess.Read))
                using(var spatial=Open(@"Local\LarpSpotifySpatial-"+pid,32,MemoryMappedFileAccess.Read))
                using(var panel=new RadioControlPanel(game,controls,metadata,spatial)) Application.Run(panel);
            }
            return 0;
        } catch(Exception) {
            MessageBox.Show("Start the game and wait for the radio to load.", "Spotify Radio Bridge",
                            MessageBoxButtons.OK,MessageBoxIcon.Information);
            return 3;
        }
    }
}
