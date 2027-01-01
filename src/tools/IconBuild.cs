using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

// Into.svg uses absolute linear gradients and relative radial gradients.
// No designer, package manager, external renderer or network access required.
internal static class IconBuild {
    static double N(XElement x,string name) {
        return double.Parse((string)x.Attribute(name),CultureInfo.InvariantCulture);
    }
    static DrawingVisual ReadMark(string path) {
        var root=XElement.Load(path);
        XNamespace svg=root.Name.Namespace;
        var fills=new Dictionary<string,Brush>();
        foreach(var g in root.Element(svg+"defs").Elements()){
            GradientBrush b;
            if(g.Name==svg+"linearGradient"){
                b=new LinearGradientBrush{
                    MappingMode=BrushMappingMode.Absolute,
                    StartPoint=new Point(N(g,"x1"),N(g,"y1")),
                    EndPoint=new Point(N(g,"x2"),N(g,"y2"))
                };
            }else if(g.Name==svg+"radialGradient"){
                var center=new Point(N(g,"cx"),N(g,"cy"));
                b=new RadialGradientBrush{
                    MappingMode=BrushMappingMode.RelativeToBoundingBox,
                    Center=center,GradientOrigin=center,RadiusX=N(g,"r"),RadiusY=N(g,"r")
                };
            }else throw new FormatException("Unsupported SVG gradient: "+g.Name);
            b.SpreadMethod=GradientSpreadMethod.Pad;
            foreach(var stop in g.Elements(svg+"stop")){
                Color c=(Color)ColorConverter.ConvertFromString((string)stop.Attribute("stop-color"));
                if(stop.Attribute("stop-opacity")!=null)c.A=(byte)Math.Round(255*N(stop,"stop-opacity"));
                b.GradientStops.Add(new GradientStop(c,N(stop,"offset")));
            }
            b.Freeze();fills.Add("url(#"+(string)g.Attribute("id")+")",b);
        }
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            foreach(var x in root.Elements()){
                if(x.Name.LocalName=="defs"||x.Name.LocalName=="title")continue;
                Brush fill=fills[(string)x.Attribute("fill")];
                if(x.Name.LocalName=="circle")
                    dc.DrawEllipse(fill,null,new Point(N(x,"cx"),N(x,"cy")),N(x,"r"),N(x,"r"));
                else if(x.Name.LocalName=="path")
                    dc.DrawGeometry(fill,null,Geometry.Parse((string)x.Attribute("d")));
                else throw new FormatException("Unsupported SVG shape: "+x.Name);
            }
        }
        return visual;
    }
    static byte[] Render(DrawingVisual mark,int size){
        int scale=size<128?8:2, extent=size*scale;
        var raw=new RenderTargetBitmap(extent,extent,96*extent/128d,96*extent/128d,PixelFormats.Pbgra32);
        raw.Render(mark);
        var pixels=new byte[extent*extent*4];
        raw.CopyPixels(pixels,extent*4,0);
        var data=new byte[size*size*4];
        for(int y=0;y<size;y++)for(int x=0;x<size;x++)for(int c=0;c<4;c++){
            int sum=0;
            for(int j=0;j<scale;j++)for(int i=0;i<scale;i++)
                sum+=pixels[4*((y*scale+j)*extent+x*scale+i)+c];
            data[4*(y*size+x)+c]=(byte)((sum+scale*scale/2)/(scale*scale));
        }
        var bmp=BitmapSource.Create(size,size,96,96,PixelFormats.Pbgra32,null,data,size*4);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var stream=new MemoryStream()){png.Save(stream);return stream.ToArray();}
    }
    [STAThread]
    static void Main(string[] args){
        var dir=args[0];
        var mark=ReadMark(Path.Combine(dir,"Into.svg"));
        int[] sizes={16,20,24,28,32,36,40,48,60,64,72,80,96,128,256};
        using(var buffer=new MemoryStream())
        using(var body=new MemoryStream())
        using(var file=new BinaryWriter(buffer)){
            file.Write((short)0);file.Write((short)1);file.Write((short)sizes.Length);
            foreach(int s in sizes){
                byte[] png=Render(mark,s);
                if(s==128)File.WriteAllBytes(Path.Combine(dir,"Into-128.png"),png);
                file.Write((byte)s);file.Write((byte)s);file.Write((short)0);file.Write((short)1);file.Write((short)32);
                file.Write(png.Length);file.Write(6+16*sizes.Length+(int)body.Length);
                body.Write(png,0,png.Length);
            }
            file.Write(body.ToArray());
            File.WriteAllBytes(Path.Combine(dir,"Into.ico"),buffer.ToArray());
        }
        File.WriteAllBytes(Path.Combine(dir,"Into.png"),Render(mark,512));
    }
}
