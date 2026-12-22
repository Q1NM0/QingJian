using System;
using System.Linq;
using System.Windows.Media;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        static readonly string[] accents={"#007865","#295CAA","#6947A8","#9C492D"};
        string accentHex=ReadAccent();
        internal static bool ValidAccent(string text)
        {
            return text!=null && text.Length==7 && text[0]=='#' && text.Skip(1).All(Uri.IsHexDigit);
        }
        internal static string ReadAccent()
        {
            var s=SafeStore.Read("accent-31.txt").Trim();
            return ValidAccent(s)?s:accents[0];
        }
        static Color Blend(Color a,Color b,double p)
        {
            return Color.FromRgb((byte)Math.Round(a.R*(1-p)+b.R*p),(byte)Math.Round(a.G*(1-p)+b.G*p),(byte)Math.Round(a.B*(1-p)+b.B*p));
        }
        static double Linear(byte n){double v=n/255.0;return v<=0.04045?v/12.92:Math.Pow((v+0.055)/1.055,2.4);}
        internal Color AccentColor(bool solid)
        {
            return ThemeColor(accentHex,!solid && night);
        }
        internal static Color ThemeColor(string hex,bool bright)
        {
            Color c=Color.FromRgb(Convert.ToByte(hex.Substring(1,2),16),Convert.ToByte(hex.Substring(3,2),16),Convert.ToByte(hex.Substring(5,2),16));
            for(int i=0;i<18 && .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B)>.18;i++)c=Blend(c,Colors.Black,.095);
            if(bright)return Blend(c,Colors.White,.62);
            return c;
        }
        void ApplyAccent()
        {
            Color ink=AccentColor(false),solid=AccentColor(true);
            win.Resources["QJAccentBase"]=new SolidColorBrush(solid);
            foreach(var s in new[]{"007865","008364","006651","006E5D","008268","15575D"})
                win.Resources["QJ"+s]=new SolidColorBrush(ink);
            var bg=night?Color.FromRgb(24,39,49):Colors.White;
            Color focus=night?(accentHex==accents[0]?Color.FromRgb(98,227,195):ink):solid;
            win.Resources["FocusAccent"]=new SolidColorBrush(focus);
            win.Resources["FocusButtonText"]=new SolidColorBrush(night?Color.FromRgb(7,32,35):Colors.White);
            win.Resources["FocusGlow"]=Color.FromArgb(night?(byte)21:(byte)17,focus.R,focus.G,focus.B);
            win.Resources["gradientE9F8F4"]=Blend(bg,solid,night?.14:.06);
            win.Resources["gradientCFEEE8"]=Blend(bg,solid,night?.35:.16);
            win.Resources["QJCAE9DF"]=new SolidColorBrush(Blend(bg,ink,.20));
            win.Resources["QJE6F5EF"]=new SolidColorBrush(Blend(bg,ink,.11));
        }
    }
}
