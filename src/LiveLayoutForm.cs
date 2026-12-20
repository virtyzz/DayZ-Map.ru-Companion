using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace CrosshairMarker;

// A single interactive layered window. All coordinates are client pixels of DayZ.
internal sealed class LiveLayoutForm : Form
{
    internal enum Piece { Aim, Wheel, Tasks, Metrics, Map }
    [Flags] internal enum Edge { None=0, Left=1, Right=2, Top=4, Bottom=8 }
    private static readonly string[] Names = ["Прицел","Колесо","Задания","Мониторинг","Карта"];
    private static readonly Color Accent = Color.FromArgb(0,226,237);
    private readonly AppConfig config;
    private readonly PerformanceSettings metrics;
    private readonly int mapAlpha;
    private readonly PerformanceSnapshot snapshot;
    private readonly BattlePassOverlayForm tasks = new();
    private readonly Dictionary<Piece, Rectangle> original;
    private readonly Dictionary<Piece, Rectangle> boxes;
    private readonly Dictionary<Piece, Bitmap> images = new();
    private readonly HashSet<Piece> hidden = [];
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 16 };
    private readonly Bitmap canvas;
    private readonly Font label = new("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly IntPtr game;
    private Piece selected;
    private Rectangle bar, start;
    private Point down;
    private Edge edge;
    private bool draggingBar, dirty = true, snap = true;
    private int frame;
    private const int Cell = 91;

    public LiveLayoutForm(Rectangle area, IntPtr game, AppConfig config, BattlePassSettings quests,
        BattlePassSnapshot questSnapshot, IEnumerable<ManualTask> manual, PerformanceSettings metrics, PerformanceSnapshot snapshot, Piece selected = Piece.Aim, MapOverlaySettings? map = null)
    {
        this.selected = selected;
        this.config = config;
        this.metrics = metrics;
        mapAlpha = (map?.Opacity ?? 50) * 255 / 100;
        this.snapshot = snapshot with { Fps = snapshot.Fps ?? 124, Ping = snapshot.Ping ?? 42 };
        this.game = game;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Bounds = area;
        canvas = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
        var demo = quests.Clone();
        demo.OverlayVisible = demo.OverlayEditingEnabled = demo.OverlayCollapsed = false;
        tasks.Apply(demo, questSnapshot, manual);
        var wheel = config.Wheel;
        int diameter = wheel.Diameter == 0 ? Math.Clamp(area.Height*2/5,380,540) : wheel.Diameter;
        Rectangle Center(int size, int x, int y)
        {
            size = Math.Min(size, Math.Min(area.Width, area.Height));
            return Fit(new Rectangle((area.Width-size)/2+x,(area.Height-size)/2+y,size,size),area.Size);
        }
        original = new()
        {
            [Piece.Aim] = Center((int)Math.Round(config.AimScale*1.6),config.AimOffsetX,config.AimOffsetY),
            [Piece.Wheel] = Center(diameter,wheel.OffsetX,wheel.OffsetY),
            [Piece.Tasks] = Fit(new Rectangle(quests.Left,quests.Top,quests.Width,quests.Height),area.Size),
            [Piece.Map] = (map ?? new MapOverlaySettings()).GetBounds(new Rectangle(Point.Empty,area.Size)),
            [Piece.Metrics] = metrics.GetBounds(new Rectangle(Point.Empty,area.Size))
        };
        boxes = new(original);
        // Keep the floating controls clear of the user's existing arrangement.
        bar = new[] {Height-92,24}.Select(y=>new Rectangle((Width-Cell*9)/2,y,Cell*9,68))
            .MinBy(candidate=>boxes.Values.Sum(r=>{
                var overlap=Rectangle.Intersect(candidate,r);
                return overlap.Width*overlap.Height;
            }));
        refresh.Tick += (_,_) =>
        {
            if (++frame%15==0 && game!=IntPtr.Zero && GameWindowActivity.GetVisibleWindowState(game)?.ClientBounds != Bounds)
            {
                DialogResult = DialogResult.Cancel;
                return;
            }
            if (dirty) PaintScene();
        };
    }

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x80; return p; }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PaintScene();
        refresh.Start();
        Activate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            foreach (var image in images.Values) image.Dispose();
            images.Clear();
            tasks.Dispose();
            label.Dispose();
            canvas.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Rectangle Fit(Rectangle r, Size screen)
    {
        r.Width = Math.Min(r.Width,screen.Width);
        r.Height = Math.Min(r.Height,screen.Height);
        r.X = Math.Clamp(r.X,0,screen.Width-r.Width);
        r.Y = Math.Clamp(r.Y,0,screen.Height-r.Height);
        return r;
    }

    internal static Rectangle Adjust(Piece id, Rectangle r, Edge edges, int dx, int dy, Size screen, bool snap)
    {
        int Round(int n) => snap ? (int)Math.Round(n/10d)*10 : n;
        if (edges == Edge.None)
            return Fit(new Rectangle(Round(r.X+dx),Round(r.Y+dy),r.Width,r.Height),screen);
        int sx = edges.HasFlag(Edge.Left) ? -1 : edges.HasFlag(Edge.Right) ? 1 : 0;
        int sy = edges.HasFlag(Edge.Top) ? -1 : edges.HasFlag(Edge.Bottom) ? 1 : 0;
        int availableX = sx<0 ? r.Right : screen.Width-r.Left;
        int availableY = sy<0 ? r.Bottom : screen.Height-r.Top;
        if (id is Piece.Aim or Piece.Wheel)
        {
            if (sx==0) availableX = r.Width + 2*Math.Min(r.Left,screen.Width-r.Right);
            if (sy==0) availableY = r.Height + 2*Math.Min(r.Top,screen.Height-r.Bottom);
            int delta = Math.Abs(sx*dx)>=Math.Abs(sy*dy) ? sx*dx : sy*dy;
            double unit = id==Piece.Aim ? 1.6 : 1;
            int limit = Math.Min(id==Piece.Aim ? 400 : 1000,(int)Math.Floor((Math.Min(availableX,availableY)+.49)/unit));
            int size = Math.Clamp((int)Math.Round((r.Width+Round(delta))/unit),id==Piece.Aim ? 25 : 260,limit);
            int side = (int)Math.Round(size*unit);
            return new Rectangle(r.X+(int)Math.Floor((r.Width-side)*(1-sx)/2d),
                r.Y+(int)Math.Floor((r.Height-side)*(1-sy)/2d),side,side);
        }
        var (minW,minH,maxW,maxH) = id switch
        {
            Piece.Map => (160,160,screen.Width,screen.Height),
            Piece.Tasks => (220,92,900,850),
            _ => (120,32,1200,500)
        };
        int w = sx==0 ? r.Width : Math.Clamp(r.Width+Round(sx*dx),minW,Math.Min(availableX,maxW));
        int h = sy==0 ? r.Height : Math.Clamp(r.Height+Round(sy*dy),minH,Math.Min(availableY,maxH));
        return new Rectangle(sx<0?r.Right-w:r.X,sy<0?r.Bottom-h:r.Y,w,h);
    }

    public bool Changed(Piece id) => boxes[id] != original[id];

    public void ApplyTo(AppConfig target, BattlePassSettings quests, PerformanceSettings performance, MapOverlaySettings? map = null)
    {
        if (map != null && Changed(Piece.Map))
        {
            var r = boxes[Piece.Map];
            (map.Left,map.Top,map.Width,map.Height) = (r.X,r.Y,r.Width,r.Height);
        }
        var aim=boxes[Piece.Aim];
        var wheel=boxes[Piece.Wheel];
        var q=boxes[Piece.Tasks];
        var f=boxes[Piece.Metrics];
        if (Changed(Piece.Aim))
        {
            target.AimOffsetX=aim.X-(Width-aim.Width)/2;
            target.AimOffsetY=aim.Y-(Height-aim.Height)/2;
            if (aim.Width!=original[Piece.Aim].Width) target.AimScale=(int)Math.Round(aim.Width/1.6);
        }
        if (Changed(Piece.Wheel))
        {
            target.Wheel.OffsetX=wheel.X-(Width-wheel.Width)/2;
            target.Wheel.OffsetY=wheel.Y-(Height-wheel.Height)/2;
            if (wheel.Width!=original[Piece.Wheel].Width) target.Wheel.Diameter=wheel.Width;
        }
        if (Changed(Piece.Tasks)) (quests.Left,quests.Top,quests.Width,quests.Height)=(q.X,q.Y,q.Width,q.Height);
        if (Changed(Piece.Metrics)) (performance.Left,performance.Top,performance.Width,performance.Height)=(f.X,f.Y,f.Width,f.Height);
    }

    private Bitmap Picture(Piece id)
    {
        var size=boxes[id].Size;
        if (images.TryGetValue(id,out var old) && old.Size==size) return old;
        old?.Dispose();
        if (id==Piece.Tasks)
        {
            tasks.ClientSize=size;
            var picture=new Bitmap(size.Width,size.Height);
            tasks.DrawToBitmap(picture,new Rectangle(Point.Empty,size));
            return images[id]=picture;
        }
        return images[id]=id switch
        {
            Piece.Aim=>CrosshairRenderer.RenderBitmap(size,config.CurrentProfile,(int)Math.Round(size.Width/1.6)),
            Piece.Wheel=>WheelRenderer.Render(size.Width,config.Wheel,-1,false,layout:true),
            _=>PerformanceOverlayRenderer.Render(size,metrics,snapshot)
        };
    }

    private IEnumerable<Piece> FrontFirst() => boxes.Keys.Where(id=>!hidden.Contains(id)).OrderByDescending(id=>id==selected);

    internal Bitmap Snapshot() => new(canvas);

    private void PaintScene()
    {
        dirty=false;
        using (var g=Graphics.FromImage(canvas))
        {
            g.Clear(Color.FromArgb(26,5,12,16));
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var grid=new Pen(Color.FromArgb(36,216,236,255));
            using var accent=new Pen(Accent,2);
            using var dotted=new Pen(Color.FromArgb(190,205,220,230)) { DashStyle=DashStyle.Dash };
            using var fill=new SolidBrush(Accent);
            using var dark=new SolidBrush(Color.FromArgb(246,23,30,35));
            using var format=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
            if (snap)
            {
                for (int x=Width/2%50;x<Width;x+=50) g.DrawLine(grid,x,0,x,Height);
                for (int y=Height/2%50;y<Height;y+=50) g.DrawLine(grid,0,y,Width,y);
            }
            using var center=new Pen(Color.FromArgb(105,Accent));
            g.DrawLine(center,Width/2,0,Width/2,Height);
            g.DrawLine(center,0,Height/2,Width,Height/2);
            foreach (var id in FrontFirst().Reverse())
            {
                var r=boxes[id];
                if (id==Piece.Map)
                {
                    using var shade = new SolidBrush(Color.FromArgb(mapAlpha,20,45,43));
                    g.FillRectangle(shade,r);
                    g.DrawString("Карта",label,Brushes.White,r,format);
                }
                else if (id==Piece.Wheel && selected==Piece.Aim && r.IntersectsWith(boxes[Piece.Aim]))
                {
                    using var tint = new ImageAttributes();
                    tint.SetColorMatrix(new ColorMatrix { Matrix33 = .50f });
                    g.DrawImage(Picture(id),r,0,0,r.Width,r.Height,GraphicsUnit.Pixel,tint);
                }
                else g.DrawImageUnscaled(Picture(id),r.Location);
                g.DrawRectangle(id==selected?accent:dotted,r.Left+1,r.Top+1,r.Width-2,r.Height-2);
                if (id!=selected) continue;
                foreach (var x in new[]{r.Left+4,r.Left+r.Width/2,r.Right-4})
                foreach (var y in new[]{r.Top+4,r.Top+r.Height/2,r.Bottom-4})
                    if (x!=r.Left+r.Width/2 || y!=r.Top+r.Height/2) g.FillRectangle(fill,x-3,y-3,6,6);
            }
            g.FillRectangle(dark,bar);
            var active=boxes[selected];
            g.DrawString($"≡  {Names[(int)selected]}     X {active.X}    Y {active.Y}     {active.Width} × {active.Height}       ПКМ скрывает блок    •    Enter применяет    •    Esc отменяет",
                label,Brushes.LightGray,new Rectangle(bar.Left,bar.Top,bar.Width,31),format);
            for (int i=0;i<9;i++)
            {
                var cell=new Rectangle(bar.Left+i*Cell+3,bar.Top+32,Cell-6,32);
                if (i==8) g.FillRectangle(fill,cell);
                if (i==(int)selected || i==5 && snap) g.DrawRectangle(accent,cell);
                var title=i<5?Names[i]:i switch {5=>"Сетка",6=>"Вернуть",7=>"Отмена",_=>"Применить"};
                g.DrawString(title,label,i==8?Brushes.Black:i<5 && hidden.Contains((Piece)i)?Brushes.Gray:Brushes.White,cell,format);
            }
        }
        LayeredWindowBitmap.Apply(this,canvas);
    }

    private (Piece? Id, Edge Side) Hit(Point point)
    {
        foreach (var id in FrontFirst())
        {
            var r=boxes[id];
            if (!Rectangle.Inflate(r,3,3).Contains(point)) continue;
            var horizontal = point.X<=r.Left+8?Edge.Left:point.X>=r.Right-8?Edge.Right:Edge.None;
            var vertical = point.Y<=r.Top+8?Edge.Top:point.Y>=r.Bottom-8?Edge.Bottom:Edge.None;
            return (id,horizontal|vertical);
        }
        return (null,Edge.None);
    }

    private bool dragging;
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (dragging) return;
        var (piece,side)=Hit(e.Location);
        bool inBar=bar.Contains(e.Location);
        int cell=(e.X-bar.X)/Cell;
        if (e.Button==MouseButtons.Right)
        {
            if (inBar) piece=cell is >=0 and <5 ? (Piece)cell : null;
            if (piece is {} hide && !hidden.Contains(hide) && hidden.Count<4)
            {
                hidden.Add(hide);
                selected=FrontFirst().First();
                dirty=true;
            }
            return;
        }
        if (e.Button!=MouseButtons.Left) return;
        down=e.Location;
        draggingBar=inBar;
        if (inBar && e.Y>=bar.Top+31)
        {
            if (cell<5) { selected=(Piece)cell;hidden.Remove(selected); }
            else if (cell==5) snap=!snap;
            else if (cell==6) boxes[selected]=original[selected];
            else DialogResult=cell==7?DialogResult.Cancel:DialogResult.OK;
            dirty=true;
            return;
        }
        if (!inBar)
        {
            if (piece==null) return;
            selected=piece.Value;
            edge=side;
        }
        start=inBar?bar:boxes[selected];
        Capture=dragging=dirty=true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging && Capture)
        {
            var dx=e.X-down.X;
            var dy=e.Y-down.Y;
            if (draggingBar) bar=Fit(new Rectangle(start.X+dx,start.Y+dy,start.Width,start.Height),ClientSize);
            else boxes[selected]=Adjust(selected,start,edge,dx,dy,ClientSize,snap && !ModifierKeys.HasFlag(Keys.Alt));
            dirty=true;
            return;
        }
        var (piece,side)=Hit(e.Location);
        Cursor=bar.Contains(e.Location)?(e.Y<bar.Top+31?Cursors.SizeAll:Cursors.Hand):piece==null?Cursors.Default:side switch
        {
            Edge.Left or Edge.Right=>Cursors.SizeWE,
            Edge.Top or Edge.Bottom=>Cursors.SizeNS,
            Edge.None=>Cursors.SizeAll,
            _=>side==(Edge.Left|Edge.Top) || side==(Edge.Right|Edge.Bottom)?Cursors.SizeNWSE:Cursors.SizeNESW
        };
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) dragging=false;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragging=Capture=false;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key=keyData&Keys.KeyCode;
        if (key==Keys.Escape) { DialogResult=DialogResult.Cancel; return true; }
        if (key==Keys.Enter) { DialogResult=DialogResult.OK; return true; }
        var step=keyData.HasFlag(Keys.Shift)?10:1;
        if (key is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            boxes[selected]=Adjust(selected,boxes[selected],Edge.None,
                key==Keys.Left?-step:key==Keys.Right?step:0,key==Keys.Up?-step:key==Keys.Down?step:0,ClientSize,false);
            dirty=true;
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
}
