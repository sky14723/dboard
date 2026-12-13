using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Graphics.Canvas;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace DBoard;

internal sealed class BoardDocumentData
{
    public int Version { get; set; } = 2;
    public int Background { get; set; }
    /// <summary>Background pattern (none, grid, lines, dots). Older files without it have none.</summary>
    public int Pattern { get; set; }
    public float CanvasWidth { get; set; }
    public float CanvasHeight { get; set; }
    public List<InkStrokeData> Strokes { get; set; } = [];
    public List<BoardShapeData> Shapes { get; set; } = [];
    public List<BoardPictureData> Pictures { get; set; } = [];
}
internal sealed record InkPointData(float X,float Y);
internal sealed record InkStrokeData(List<InkPointData> Points,uint Color,float Width,int Style,bool Marker,int PenKind=0);
internal sealed record BoardBoundsData(double X,double Y,double Width,double Height);
internal sealed record BoardPictureData(string Entry,BoardBoundsData Bounds);
internal sealed record BoardShapeData(int Kind,BoardBoundsData Bounds,bool FillEnabled,bool FillGradient,uint FillStart,uint FillEnd,
    bool StrokeGradient,uint StrokeStart,uint StrokeEnd,float StrokeWidth,bool GradientVertical,string Text="",float FontSize=28,uint TextColor=4278190080,bool LineFlipped=false);

[JsonSerializable(typeof(BoardDocumentData))]
[JsonSourceGenerationOptions(WriteIndented=true)]
internal partial class BoardDocumentJsonContext : JsonSerializerContext { }

internal sealed partial class BoardInk
{
    public float DocumentWidth { get; private set; }
    public float DocumentHeight { get; private set; }
    private static uint Pack(Color c) => (uint)(c.A<<24|c.R<<16|c.G<<8|c.B);
    private static Color Unpack(uint c) => Windows.UI.Color.FromArgb((byte)(c>>24),(byte)(c>>16),(byte)(c>>8),(byte)c);
    private static BoardBoundsData BoundsData(Rect r) => new(r.X,r.Y,r.Width,r.Height);
    private static async Task<CanvasBitmap> LoadPictureBitmapAsync(byte[] bytes)
    {
        using var stream=new InMemoryRandomAccessStream();
        using(var writer=new DataWriter(stream.GetOutputStreamAt(0))) {writer.WriteBytes(bytes);await writer.StoreAsync();writer.DetachStream();}
        stream.Seek(0);
        return await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(),stream);
    }
    private static Rect ReadBounds(BoardBoundsData r)
    {
        if(r is null || !double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height)
            || r.Width<=0 || r.Height<=0 || r.Width>16384 || r.Height>16384 || Math.Abs(r.X)>1000000 || Math.Abs(r.Y)>1000000)
            throw new InvalidDataException(Texts.Get("InvalidBoard"));
        return new Rect(r.X,r.Y,r.Width,r.Height);
    }

    public async Task SaveDocumentAsync(string path,int background,float width,float height)
    {
        using var archive=ZipFile.Open(path,ZipArchiveMode.Create);
        await WriteBoardAsync(archive,"",Capture(),background,Pattern,Math.Max(DocumentWidth,width),Math.Max(DocumentHeight,height));
    }

    /// <summary>Writes board content as <paramref name="prefix"/>board.json and its pictures into an open archive
    /// (a .dboard file, or one page of a lesson file).</summary>
    internal static async Task WriteBoardAsync(ZipArchive archive,string prefix,Snapshot content,int background,int pattern,float width,float height)
    {
        var document=new BoardDocumentData
        {
            Background=background,Pattern=pattern,CanvasWidth=Math.Max(1,width),CanvasHeight=Math.Max(1,height),
            Strokes=content.Strokes.Select(s=>new InkStrokeData(s.Points.Select(p=>new InkPointData(p.X,p.Y)).ToList(),Pack(s.Color),s.Width,s.Style,s.Marker,s.PenKind)).ToList(),
            Shapes=content.Shapes.Select(s=>new BoardShapeData((int)s.Kind,BoundsData(s.Bounds),s.FillEnabled,s.FillGradient,Pack(s.FillStart),Pack(s.FillEnd),
                s.StrokeGradient,Pack(s.StrokeStart),Pack(s.StrokeEnd),s.StrokeWidth,s.GradientVertical,s.Text,s.FontSize,Pack(s.TextColor),s.LineFlipped)).ToList()
        };
        for(int i=0;i<content.Pictures.Length;i++)
        {
            var picture=content.Pictures[i];
            string name=$"{prefix}pictures/{i}.png";
            document.Pictures.Add(new BoardPictureData(name,BoundsData(picture.Bounds)));
            using var encoded=new InMemoryRandomAccessStream();
            await picture.Bitmap.SaveAsync(encoded,CanvasBitmapFileFormat.Png);
            using var reader=new DataReader(encoded.GetInputStreamAt(0));
            uint size=checked((uint)encoded.Size);
            await reader.LoadAsync(size);
            byte[] bytes=new byte[size];reader.ReadBytes(bytes);
            using var entry=archive.CreateEntry(name,CompressionLevel.NoCompression).Open();
            await entry.WriteAsync(bytes);
        }
        using var json=archive.CreateEntry(prefix+"board.json",CompressionLevel.Optimal).Open();
        await JsonSerializer.SerializeAsync(json,document,BoardDocumentJsonContext.Default.BoardDocumentData);
    }

    public async Task<int> LoadDocumentAsync(string path)
    {
        using var archive=ZipFile.OpenRead(path);
        var (document,content)=await ReadBoardAsync(archive,"");
        End();pointer=null;holdTimer.Stop();pendingHold=holdRecognized=false;
        // Undo history may still use the old pictures: drop it with them.
        ClearHistory();
        foreach(var bitmap in ownedBitmaps) bitmap.Dispose();
        ownedBitmaps.Clear();
        foreach(var picture in content.Pictures) ownedBitmaps.Add(picture.Bitmap);
        pictures.Clear();pictures.AddRange(content.Pictures.Select(p=>new Picture(p.Bitmap,p.Bounds)));
        strokes.Clear();strokes.AddRange(content.Strokes);
        shapes.Clear();shapes.AddRange(content.Shapes);
        ClearSelection();Pattern=document.Pattern;ResetView();DocumentWidth=document.CanvasWidth;DocumentHeight=document.CanvasHeight;
        Dirty=false;Invalidate();SelectionChanged?.Invoke();
        return document.Background;
    }

    /// <summary>Reads and checks <paramref name="prefix"/>board.json and its pictures. The caller owns the returned bitmaps.</summary>
    internal static async Task<(BoardDocumentData Document,Snapshot Content)> ReadBoardAsync(ZipArchive archive,string prefix)
    {
        var json=archive.GetEntry(prefix+"board.json")??throw new InvalidDataException(Texts.Get("InvalidBoard"));
        if(json.Length>128*1024*1024) throw new InvalidDataException(Texts.Get("InvalidBoard"));
        using var input=json.Open();
        var document=await JsonSerializer.DeserializeAsync(input,BoardDocumentJsonContext.Default.BoardDocumentData)
            ??throw new InvalidDataException(Texts.Get("InvalidBoard"));
        if(document.Version is <1 or >2 || document.Background is <0 or >3 || document.Pattern is <0 or >3 || !float.IsFinite(document.CanvasWidth) || !float.IsFinite(document.CanvasHeight)
            || document.CanvasWidth is <=0 or >32768 || document.CanvasHeight is <=0 or >32768 || document.Strokes is null || document.Shapes is null || document.Pictures is null
            || document.Strokes.Count>100000 || document.Shapes.Count>10000 || document.Pictures.Count>1000)
            throw new InvalidDataException(Texts.Get("InvalidBoard"));
        var loadedStrokes=new List<Stroke>();
        long pointCount=0;
        foreach(var s in document.Strokes)
        {
            if(s is null || s.Points is null || (pointCount+=s.Points.Count)>8000000 || !float.IsFinite(s.Width) || s.Width is <=0 or >1024 || s.Style is <0 or >3 || s.PenKind is <0 or >2
                || s.Points.Any(p=>p is null || !float.IsFinite(p.X) || !float.IsFinite(p.Y) || Math.Abs(p.X)>1000000 || Math.Abs(p.Y)>1000000))
                throw new InvalidDataException(Texts.Get("InvalidBoard"));
            if(s.Points.Count>0) loadedStrokes.Add(new Stroke(s.Points.Select(p=>new Vector2(p.X,p.Y)).ToList(),Unpack(s.Color),s.Width,s.Style,s.Marker,s.PenKind));
        }
        var loadedShapes=new List<BoardShape>();
        foreach(var s in document.Shapes)
        {
            if(s is null || s.Kind is <0 or >5 || !float.IsFinite(s.StrokeWidth) || s.StrokeWidth is <0 or >1024 || !float.IsFinite(s.FontSize) || s.FontSize is <8 or >200 || s.Text?.Length>100000)
                throw new InvalidDataException(Texts.Get("InvalidBoard"));
            loadedShapes.Add(new BoardShape {Kind=(BoardShapeKind)s.Kind,Bounds=ReadBounds(s.Bounds),FillEnabled=s.FillEnabled,FillGradient=s.FillGradient,
                FillStart=Unpack(s.FillStart),FillEnd=Unpack(s.FillEnd),StrokeGradient=s.StrokeGradient,StrokeStart=Unpack(s.StrokeStart),
                StrokeEnd=Unpack(s.StrokeEnd),StrokeWidth=s.StrokeWidth,GradientVertical=s.GradientVertical,Text=s.Text??"",FontSize=s.FontSize,TextColor=Unpack(s.TextColor),LineFlipped=s.LineFlipped});
        }
        var loadedPictures=new List<Picture>();
        try
        {
            long imageBytes=0;
            foreach(var p in document.Pictures)
            {
                if(p is null || string.IsNullOrEmpty(p.Entry)) throw new InvalidDataException(Texts.Get("InvalidBoard"));
                var bounds=ReadBounds(p.Bounds);
                var entry=archive.GetEntry(p.Entry)??throw new InvalidDataException(Texts.Get("InvalidBoard"));
                if(entry.Length>64*1024*1024 || (imageBytes+=entry.Length)>512*1024*1024) throw new InvalidDataException(Texts.Get("InvalidBoard"));
                using var source=entry.Open();using var bytes=new MemoryStream();
                await source.CopyToAsync(bytes);
                var bitmap=await LoadPictureBitmapAsync(bytes.ToArray());
                loadedPictures.Add(new Picture(bitmap,bounds));
            }
        }
        catch {foreach(var picture in loadedPictures) picture.Bitmap.Dispose();throw;}
        return (document,new Snapshot(loadedStrokes.ToArray(),loadedShapes.ToArray(),loadedPictures.Select(p=>(p.Bitmap,p.Bounds)).ToArray()));
    }
}
