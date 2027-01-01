using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Into {
    // Use system composition with opaque, independently readable fallbacks.
    internal static class Appearance {
        [StructLayout(LayoutKind.Sequential)]
        struct Margins {public int Left,Right,Top,Bottom;}
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int item,ref int value,int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h,ref Margins area);
        static readonly Dictionary<Window,bool> surfaces=new Dictionary<Window,bool>();
        public static bool Snapshot {get;set;}
        public static string Mode { get; private set; }
        public static bool Dark {get;private set;}
        public static bool Contrast {get;private set;}
        static bool glass;
        static string previous;
        static int Value(string sub,string name,int fallback) {
            try {
                object v=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\"+sub,name,fallback);
                return v is int ? (int)v:fallback;
            } catch{return fallback;}
        }
        const string Personalize=@"CurrentVersion\Themes\Personalize";
        static Color C(string hex){return (Color)ColorConverter.ConvertFromString("#"+hex);}
        static double Linear(byte b){
            double n=b/255d;return n<=0.04045?n/12.92:Math.Pow((n+0.055)/1.055,2.4);
        }
        static double Luminance(Color c){return 0.2126*Linear(c.R)+0.7152*Linear(c.G)+0.0722*Linear(c.B);}
        static Color Accent(int value,bool night) {
            Color color=value==0?C(night?"60CDFF":"0067C0"):Color.FromRgb((byte)value,(byte)(value>>8),(byte)(value>>16));
            // Keep foreground contrast on both control fills and text on the base.
            for(int j=0;j<26;j++){
                double y=Luminance(color);
                if(night?y>=0.43:y<=0.148)break;
                int k=night?31:0;
                color=Color.FromRgb((byte)(color.R*0.876+k),(byte)(color.G*0.876+k),(byte)(color.B*0.876+k));
            }
            return color;
        }
        static void Put(string name,Color c) {
            var brush=new SolidColorBrush(c);brush.Freeze();Application.Current.Resources[name]=brush;
        }
        static void Token(string name,string light,string dark,Color system){
            Put(name,Contrast?system:C(Dark?dark:light));
        }
        public static string Normalize(string preference){
            return preference=="Light"||preference=="Dark"?preference:"System";
        }
        public static void Apply(string preference,bool force=false){
            Mode=Normalize(preference);
            Contrast=SystemParameters.HighContrast;
            Dark=Contrast?Luminance(SystemColors.WindowColor)<0.4:
                Mode=="Dark" || (Mode=="System" && Value(Personalize,"AppsUseLightTheme",1)==0);
            int accent=Value("DWM","AccentColor",0);
            glass=!Snapshot&&!Contrast&&Value(Personalize,"EnableTransparency",1)==1&&!SystemParameters.IsRemoteSession&&RenderCapability.Tier>0;
            string signature=Mode+"/"+Dark+"/"+Contrast+"/"+accent+"/"+glass;
            if(!force&&signature==previous)return;
            previous=signature;
            Color fg=SystemColors.WindowTextColor,bg=SystemColors.WindowColor,border=SystemColors.WindowTextColor;
            Token("Canvas","F3F3F3","202020",bg);
            Token("Flyout","F9F9F9","2C2C2C",bg);
            Token("Ink","1A1A1A","FFFFFF",fg);
            Token("Sub","5B5B5B","D1D1D1",fg);
            Token("Hint","676767","BCBCBC",fg);
            Token("Disabled","777777","AAAAAA",SystemColors.GrayTextColor);
            Token("CardFill","BFFFFFFF","0FFFFFFF",bg);
            Token("RowFill","70FFFFFF","06FFFFFF",bg);
            Token("Divider","10000000","17FFFFFF",border);
            Token("Stroke","19000000","21FFFFFF",border);
            Token("Edge","27000000","35FFFFFF",border);
            Token("ButtonFill","E6FFFFFF","12FFFFFF",bg);
            Token("ButtonHover","FFFCFCFC","1CFFFFFF",bg);
            Token("SubtleHover","0A000000","10FFFFFF",bg);
            Token("Pressed","10000000","0BFFFFFF",bg);
            Token("FieldFill","DDFFFFFF","0FFFFFFF",bg);
            Token("FieldEdit","FFFFFF","1E1E1E",bg);
            Token("FieldLine","858585","A6A6A6",border);
            Token("Track","8A8A8A","A4A4A4",border);
            Token("KeyFill","FCFCFC","393939",bg);
            Token("Starred","975600","FFCE67",fg);
            Token("Alert","9D4B00","FFCC89",fg);
            Token("AlertFill","FFF4CE","493920",bg);
            Token("Error","C42B1C","FF99A4",fg);
            Token("Positive","0F7638","6CCB5F",fg);
            Token("Focus","161616","FFFFFF",fg);
            Token("Matte","69F4F5F6","56222222",bg);
            Token("Frost","9DFAFAFA","AD2A2A2A",bg);
            Put("Accent",Contrast?SystemColors.HighlightColor:Accent(accent,Dark));
            Put("OnAccent",Contrast?SystemColors.HighlightTextColor:C(Dark?"000000":"FFFFFF"));
            Put("LinkInk",Contrast?fg:Accent(accent,Dark));
            foreach(var pair in surfaces)Paint(pair.Key,pair.Value);
        }
        public static void Attach(Window w,bool temporary){
            if(Mode==null)Apply("System");
            w.SetResourceReference(Window.ForegroundProperty,"Ink");
            w.FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            w.Language=System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN");
            surfaces.Add(w,temporary);
            w.SourceInitialized+=(s,e)=>Paint(w,temporary);
            w.Closed+=(s,e)=>surfaces.Remove(w);
            w.SetResourceReference(Window.BackgroundProperty,temporary?"Flyout":"Canvas");
        }
        static int Set(IntPtr h,int attr,int n){return DwmSetWindowAttribute(h,attr,ref n,4);}
        static void Paint(Window w,bool temporary){
            IntPtr hwnd=new WindowInteropHelper(w).Handle;
            if(hwnd==IntPtr.Zero)return;
            var src=HwndSource.FromHwnd(hwnd);
            if(src==null||src.IsDisposed||src.CompositionTarget==null)return;
            bool backdrop=false, rounded=false;
            if(!Snapshot){
                try{
                    Set(hwnd,20,Dark?1:0);
                    rounded=Set(hwnd,33,2)==0;
                    backdrop=glass&&Set(hwnd,38,temporary?3:2)==0;
                    var margins=new Margins{Left=backdrop?-1:0,Top=backdrop?-1:0,Bottom=backdrop?-1:0,Right=backdrop?-1:0};
                    if(DwmExtendFrameIntoClientArea(hwnd,ref margins)!=0)backdrop=false;
                    if(!backdrop) Set(hwnd,38,1);
                }catch(EntryPointNotFoundException){}catch(DllNotFoundException){}
            }
            string key=backdrop?(temporary?"Frost":"Matte"):(temporary?"Flyout":"Canvas");
            src.CompositionTarget.BackgroundColor=backdrop||Snapshot?Colors.Transparent:((SolidColorBrush)Application.Current.Resources[key]).Color;
            w.Background=Brushes.Transparent;
            var surface=w.FindName("Surface") as System.Windows.Controls.Border;
            if(surface!=null){
                surface.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,key);
                surface.CornerRadius=new CornerRadius(rounded||Snapshot?8:0);
                surface.BorderThickness=new Thickness(!rounded||Contrast?1:0);
            }
        }
    }
}
