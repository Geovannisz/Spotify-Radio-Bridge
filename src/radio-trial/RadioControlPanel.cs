using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

sealed class RadioControlPanel : Form {
    static readonly Color Canvas = Color.FromArgb(20,25,24);
    static readonly Color Deck = Color.FromArgb(28,35,33);
    static readonly Color Surface = Color.FromArgb(40,50,47);
    static readonly Color Line = Color.FromArgb(66,83,76);
    static readonly Color Ink = Color.FromArgb(240,246,238);
    static readonly Color Quiet = Color.FromArgb(176,195,185);
    static readonly Color Mint = Color.FromArgb(192,245,209);
    static readonly Color Amber = Color.FromArgb(245,194,112);
    readonly Process game;
    readonly MemoryMappedViewAccessor controls, metadata, spatial;
    readonly TrackBar progress = new TrackBar {Maximum=1000, TickStyle=TickStyle.None, Dock=DockStyle.Fill,
        AccessibleName="Track position"};
    readonly TrackBar volume = new TrackBar {Maximum=100, TickStyle=TickStyle.None, Dock=DockStyle.Fill,
        AccessibleName="Radio volume"};
    readonly Label title = new Label {Dock=DockStyle.Fill, AutoEllipsis=true};
    readonly Label artist = new Label {Dock=DockStyle.Fill, AutoEllipsis=true};
    readonly Label timing = new Label {Dock=DockStyle.Fill};
    readonly Label sourceLabel = new Label {Dock=DockStyle.Fill};
    readonly Label volumeValue = new Label {Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleRight};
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
        ClientSize=new Size(680,488);
        MinimumSize=SizeFromClientSize(new Size(570,488));
        Font=new Font("Segoe UI",10);
        BackColor=Canvas;
        ForeColor=Ink;
        DoubleBuffered=true;
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        var layout=Stack(Canvas,new Padding(20,12,20,14));
        Controls.Add(layout);
        var header=Pair(70);
        var heading=Caption("Spotify Radio Bridge",17,Ink);
        header.Controls.Add(heading,0,0);
        header.Controls.Add(language,1,0);
        language.Margin=new Padding(12,8,0,0);
        StyleSelector(language);
        StyleSelector(source);
        language.Items.AddRange(translations["Language"]);
        language.SelectionChangeCommitted+=(sender,e)=>Translate();
        language.SelectedIndex=0;
        Add(layout,header,48);

        var selector=Stack(Canvas,new Padding(0,0,0,9));
        sourceLabel.ForeColor=Quiet;
        sourceLabel.TextAlign=ContentAlignment.MiddleLeft;
        source.Margin=Padding.Empty;
        Add(selector,sourceLabel,23);
        Add(selector,source,31);
        Add(layout,selector,63);

        var deck=Stack(Deck,new Padding(16,10,16,10));
        var trackRow=new TableLayoutPanel {Dock=DockStyle.Fill, ColumnCount=2, Margin=Padding.Empty};
        trackRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,108));
        trackRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        trackRow.Controls.Add(new RecordMark {Dock=DockStyle.Fill, Margin=new Padding(0,0,10,0), TabStop=false},0,0);
        var trackText=Stack(Deck,Padding.Empty);
        title.Font=new Font("Segoe UI Semibold",22);
        title.TextAlign=ContentAlignment.BottomLeft;
        artist.ForeColor=Quiet;
        artist.Font=new Font("Segoe UI",12);
        artist.TextAlign=ContentAlignment.MiddleLeft;
        Add(trackText,title,0);
        Add(trackText,artist,33);
        trackRow.Controls.Add(trackText,1,0);
        Add(deck,trackRow,0);
        progress.BackColor=Deck;
        progress.Margin=new Padding(0,0,0,0);
        Add(deck,progress,35);
        timing.ForeColor=Quiet;
        timing.Font=new Font("Consolas",10);
        timing.TextAlign=ContentAlignment.MiddleCenter;
        Add(deck,timing,26);
        StyleButton(previous,false);
        StyleButton(play,true);
        StyleButton(next,false);
        var transport=new TableLayoutPanel {Dock=DockStyle.Fill, ColumnCount=3, RowCount=1, Margin=Padding.Empty};
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,33));
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,34));
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,33));
        transport.Controls.Add(previous,0,0);
        transport.Controls.Add(play,1,0);
        transport.Controls.Add(next,2,0);
        Add(deck,transport,48);
        Add(layout,deck,0);

        var sound=Stack(Canvas,new Padding(0,13,0,0));
        var level=Pair(80);
        volumeLabel.TextAlign=ContentAlignment.MiddleLeft;
        volumeValue.Font=new Font("Consolas",11,FontStyle.Bold);
        volumeValue.ForeColor=Mint;
        level.Controls.Add(volumeLabel,0,0);
        level.Controls.Add(volumeValue,1,0);
        Add(sound,level,23);
        volume.BackColor=Canvas;
        volume.Margin=Padding.Empty;
        Add(sound,volume,34);
        shuffle.ForeColor=clock.ForeColor=Quiet;
        shuffle.Margin=new Padding(0,5,22,0);
        clock.Margin=new Padding(0,5,0,0);
        Add(sound,Row(shuffle,clock),37);
        Add(layout,sound,107);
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
        source.AccessibleName = sourceLabel.Text = T("Playback source");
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

    static TableLayoutPanel Stack(Color color, Padding padding) {
        return new TableLayoutPanel {Dock=DockStyle.Fill, ColumnCount=1, Padding=padding, Margin=Padding.Empty, BackColor=color};
    }

    static TableLayoutPanel Pair(int left) {
        var row=new TableLayoutPanel {Dock=DockStyle.Fill, ColumnCount=2, RowCount=1, Margin=Padding.Empty};
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,left));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100-left));
        return row;
    }

    static Label Caption(string text, float size, Color color) {
        return new Label {Text=text, Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft,
            ForeColor=color, Font=new Font("Segoe UI Semibold",size), AutoEllipsis=true, Margin=Padding.Empty};
    }

    static void StyleButton(Button button, bool primary) {
        button.AutoSize=false;
        button.Dock=DockStyle.Fill;
        button.Margin=new Padding(3,3,3,2);
        button.FlatStyle=FlatStyle.Flat;
        button.BackColor=primary ? Mint : Surface;
        button.ForeColor=primary ? Canvas : Ink;
        button.Font=new Font("Segoe UI Semibold",11);
        button.FlatAppearance.BorderColor=primary ? Mint : Line;
        button.FlatAppearance.MouseOverBackColor=primary ? Color.FromArgb(216,255,228) : Line;
        button.UseVisualStyleBackColor=false;
    }

    static void StyleSelector(ComboBox box) {
        box.BackColor=Surface;
        box.ForeColor=Ink;
        box.FlatStyle=FlatStyle.Flat;
        box.DrawMode=DrawMode.OwnerDrawFixed;
        box.ItemHeight=22;
        box.DrawItem+=(sender,e)=> {
            if (e.Index<0) return;
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using (var background=new SolidBrush(selected ? Line : Surface)) e.Graphics.FillRectangle(background,e.Bounds);
            TextRenderer.DrawText(e.Graphics,box.GetItemText(box.Items[e.Index]),box.Font,e.Bounds,Ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
    }

    sealed class RecordMark : Control {
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            int diameter=Math.Min(Width-8,Height-8);
            if(diameter<24) return;
            var disc=new Rectangle((Width-diameter)/2,(Height-diameter)/2,diameter,diameter);
            using(var gradient=new LinearGradientBrush(disc,Color.FromArgb(65,80,68),Canvas,40))
            using(var groove=new Pen(Line))
            using(var label=new SolidBrush(Amber))
            using(var center=new SolidBrush(Deck)) {
                e.Graphics.FillEllipse(gradient,disc);
                for(int inset=4;inset<diameter/3;inset+=5)
                    e.Graphics.DrawEllipse(groove,Rectangle.Inflate(disc,-inset,-inset));
                int ring=diameter/3;
                e.Graphics.FillEllipse(label,Rectangle.Inflate(disc,-ring,-ring));
                e.Graphics.FillEllipse(center,disc.X+diameter/2-3,disc.Y+diameter/2-3,6,6);
            }
        }
    }

    static void Add(TableLayoutPanel layout, Control control, int height) {
        int row=layout.RowCount++;
        layout.RowStyles.Add(height==0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,height));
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
                string performer=ReadText(224,metadata.ReadInt32(24));
                Thread.MemoryBarrier();
                if(sequence==metadata.ReadInt32(16)) {
                    title.Text=active<0 || track.Length==0 ? label : track;
                    artist.Text=active<0 || track.Length==0 ? "" : performer;
                }
            }
            var duration=controls.ReadInt64(32);
            var position=Math.Max(0,Math.Min(controls.ReadInt64(24),duration));
            timing.Text=duration>0 ? TimeLabel(position)+" / "+TimeLabel(duration) : T("Tune to the station to see track timing.");
            progress.Enabled=duration>0;
            if(!dragging) progress.Value=duration>0 ? (int)(1000.0*position/duration) : 0;
            volume.Enabled=local || spatial.ReadInt32(20)!=2;
            volume.Value=Math.Max(0,Math.Min(100,controls.ReadInt32(4)));
            volumeValue.Text=volume.Enabled ? volume.Value+"%" : "—";
            previous.Enabled=play.Enabled=next.Enabled=active>=0;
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
            var track=Encoding.UTF8.GetBytes("Night Drive");
            var artist=Encoding.UTF8.GetBytes("Sample Artist");
            metadata.Write(20,track.Length);
            metadata.Write(24,artist.Length);
            metadata.WriteArray(32,track,0,track.Length);
            metadata.WriteArray(224,artist,0,artist.Length);
            controls.Write(4,65);
            controls.Write(24,90000L);
            controls.Write(32,180000L);
            panel.UpdateView();
            if(panel.title.Text!="Night Drive" || panel.artist.Text!="Sample Artist" ||
               panel.progress.Value!=500 || panel.volumeValue.Text!="65%") return 12;
            panel.Change(0,true);
            panel.progress.Value=750;
            panel.Seek();
            if(controls.ReadInt32(0)!=1 || controls.ReadInt32(56)!=1 ||
               controls.ReadInt64(48)!=135000L) return 13;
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
