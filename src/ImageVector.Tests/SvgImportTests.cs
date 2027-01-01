using System.Net;
using System.Net.Sockets;
using System.Text;
using SkiaSharp;
using ImageVector.Core;

namespace ImageVector.Tests;

public class SvgImportTests
{
    private static string Svg(string body, string attributes = "") =>
        $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' viewBox='0 0 100 100' width='100' height='100' {attributes}>{body}</svg>";

    /// <summary>Drawings saved when the app was called Vectorite or Logo Studio open losslessly, not as an import.</summary>
    [Theory]
    [InlineData("vectorite-model")]
    [InlineData("logostudio-model")]
    public void Files_saved_under_an_earlier_name_still_open(string marker)
    {
        var document = new Document();
        document.Shapes.Add(new Shape { Kind = ShapeKind.Star, Name = "My star" });
        string svg = SvgFile.Write(document);
        Assert.Contains("imagevector-model", svg);
        var shape = Assert.Single(SvgFile.Read(svg.Replace("imagevector-model", marker)).Shapes);
        Assert.Equal((ShapeKind.Star, "My star"), (shape.Kind, shape.Name));
    }

    /// <summary>Percentage of pixels that clearly differ between two drawings.</summary>
    private static double Difference(Document a, Document b)
    {
        const int size = 200;
        using var x = SKBitmap.Decode(Raster.Png(a, size, size));
        using var y = SKBitmap.Decode(Raster.Png(b, size, size));
        int different = 0;
        for (int i = 0; i < size; i++)
            for (int j = 0; j < size; j++)
            {
                SKColor p = x.GetPixel(i, j), q = y.GetPixel(i, j);
                if (Math.Abs(p.Alpha - q.Alpha) > 60 ||
                    (q.Alpha > 200 && Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 90)) different++;
            }
        return different * 100.0 / (size * size);
    }

    private static Document Original(string svg) => new() { Width = 100, Height = 100, Shapes = { SvgImport.AsGraphic(svg, 100, 100) } };

    [Theory]
    [InlineData("<rect x='20' y='20' width='50' height='50' fill='#f00' display='none'/>")]
    [InlineData("<g style='display:none'><rect x='20' y='20' width='50' height='50' fill='#f00'/></g>")]
    [InlineData("<rect x='20' y='20' width='50' height='50' fill='#f00' visibility='hidden'/>")]
    [InlineData("<g visibility='hidden'><rect width='30' height='30'/><rect x='50' y='50' width='30' height='30' visibility='visible'/></g>")]
    [InlineData("<line x1='10' y1='50' x2='90' y2='50' stroke='#000' stroke-width='8' stroke-dasharray='10 10'/>")]
    [InlineData("<g transform='scale(2)'><line x1='5' y1='25' x2='45' y2='25' stroke='#000' stroke-width='4' stroke-dasharray='7,3,2' stroke-dashoffset='4'/></g>")]
    [InlineData("<path d='M20 80L50 20L80 80' fill='none' stroke='#000' stroke-width='20'/>")]
    [InlineData("<path d='M20 80L50 20L80 80' fill='none' stroke='#000' stroke-width='20' stroke-miterlimit='1'/>")]
    [InlineData("<path d='M20 80L50 20L80 80' fill='none' stroke='#000' stroke-width='20' stroke-linejoin='bevel' stroke-linecap='square'/>")]
    [InlineData("<path d='M20 80L50 20L80 80' fill='none' stroke='#000' stroke-width='20' stroke-linejoin='round' stroke-linecap='round'/>")]
    [InlineData("<line x1='30' y1='50' x2='70' y2='50' stroke='#000' stroke-width='30'/>")]
    [InlineData("<g opacity='.5'><rect width='40' height='40' fill='#f00'/><rect x='50' y='50' width='40' height='40' fill='#f00'/></g>")]
    public void Stays_editable_and_looks_like_the_original(string body)
    {
        // The background keeps the drawing's size when it is shown as one graphic.
        var svg = Svg("<rect width='100' height='100' fill='#fff'/>" + body);
        var doc = SvgFile.Read(svg);
        Assert.All(doc.Shapes, s => Assert.Equal(ShapeKind.Path, s.Kind));
        Assert.InRange(Difference(doc, Original(svg)), 0, .5);

        // What we save must look the same in other programs, too.
        var saved = SvgFile.Write(doc);
        Assert.InRange(Difference(doc, Original(saved)), 0, .5);
        Assert.Equal(doc.ToJson(), SvgFile.Read(saved).ToJson());
    }

    [Theory]
    [InlineData("<g opacity='.5'><rect width='60' height='60'/><rect x='30' y='30' width='60' height='60'/></g>", "")]
    [InlineData("<rect width='60' height='60'/><rect x='30' y='30' width='60' height='60'/>", "opacity='.5'")]
    public void See_through_group_with_overlaps_is_kept_whole(string body, string attributes) =>
        Assert.Equal(ShapeKind.Svg, Assert.Single(SvgFile.Read(Svg(body, attributes)).Shapes).Kind);

    [Theory]
    [InlineData("<image href='URL' width='50' height='50'/>")]
    [InlineData("<image xlink:href='URL' width='50' height='50'/>")]
    [InlineData("<use href='URL#a'/>")]
    [InlineData("<filter id='f'><feImage href='URL'/></filter><rect width='50' height='50' filter='url(#f)'/>")]
    [InlineData("<style>@import url('URL'); rect { fill: url('URL#g') }</style><rect width='50' height='50'/>")]
    [InlineData("<style>@font-face { font-family: F; src: url('URL') }</style><text y='50' font-family='F'>Hi</text>")]
    [InlineData("NESTED")]
    public async Task Never_contacts_a_server(string body)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/x.svg";
        if (body == "NESTED")
        {
            var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes(Svg($"<image href='{url}' width='50' height='50'/>")));
            body = $"<image href='data:image/svg+xml;base64,{inner}' width='50' height='50'/>";
        }
        // A request would wait for an answer that never comes, so don't wait for the import itself.
        var import = Task.Run(() => Raster.Png(SvgFile.Read(Svg("<rect width='9' height='9'/>" + body.Replace("URL", url))), 64, 64));
        await Task.WhenAny(import, Task.Delay(3000));
        Assert.False(server.Pending());
        Assert.True(import.IsCompletedSuccessfully, import.Exception?.ToString());
    }

    [Theory]
    [InlineData("<image href='http://example.invalid/x.png' width='5' height='5'/>", true)]
    [InlineData("<image href='data:image/png;base64,AAAA' width='5' height='5'/>", false)]
    [InlineData("<rect id='a' width='5' height='5'/><use href='#a'/>", false)]
    public void Tells_when_linked_pictures_are_left_out(string body, bool blocked) =>
        Assert.Equal(blocked, SvgFile.Read(Svg("<rect width='9' height='9'/>" + body)).LinksBlocked);
}
