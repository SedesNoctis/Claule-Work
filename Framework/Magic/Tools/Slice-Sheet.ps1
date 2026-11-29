# Нарезка листа иконок из ChatGPT на клетки: обрезка по непрозрачному, квадрат с полем, размер Size.
# Пример: .\Slice-Sheet.ps1 -Sheet лист.png -Cols 3 -Rows 2 -Size 256 -Out @{1='C:\...\Charge.png'; 2='...'}
param(
    [string]$Sheet, [int]$Cols, [int]$Rows, [int]$Size = 256,
    [hashtable]$Out, [double]$Margin = 0.06, [switch]$BlackToAlpha
)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class SliceUtil {
  public static Rectangle Bounds(Bitmap b, Rectangle cell, int thr) {
    var d = b.LockBits(cell, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    int minX=int.MaxValue,minY=int.MaxValue,maxX=-1,maxY=-1; byte[] row=new byte[cell.Width*4];
    for (int y=0;y<cell.Height;y++){ Marshal.Copy(d.Scan0+y*d.Stride,row,0,row.Length);
      for (int x=0;x<cell.Width;x++){ if(row[x*4+3]>thr){ if(x<minX)minX=x; if(x>maxX)maxX=x; if(y<minY)minY=y; if(y>maxY)maxY=y; } } }
    b.UnlockBits(d);
    if (maxX<0) return Rectangle.Empty;
    return new Rectangle(cell.X+minX, cell.Y+minY, maxX-minX+1, maxY-minY+1);
  }
  // чёрный фон -> прозрачность (для светящихся рун): альфа = яркость, цвет — белый
  public static void BlackToAlpha(Bitmap b) {
    var r=new Rectangle(0,0,b.Width,b.Height); var d=b.LockBits(r,ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
    byte[] buf=new byte[d.Stride*b.Height]; Marshal.Copy(d.Scan0,buf,0,buf.Length);
    for(int i=0;i<buf.Length;i+=4){ int m=Math.Max(buf[i],Math.Max(buf[i+1],buf[i+2])); buf[i]=buf[i+1]=buf[i+2]=255; buf[i+3]=(byte)m; }
    Marshal.Copy(buf,0,d.Scan0,buf.Length); b.UnlockBits(d);
  }
}
"@
$src = [Drawing.Bitmap]::new($Sheet)
$bmp = $src.Clone([Drawing.Rectangle]::new(0,0,$src.Width,$src.Height), [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$src.Dispose()
if ($BlackToAlpha) { [SliceUtil]::BlackToAlpha($bmp) }
$cw = [int]($bmp.Width / $Cols); $ch = [int]($bmp.Height / $Rows)
foreach ($k in $Out.Keys) {
    $i = [int]$k - 1; $cx = ($i % $Cols) * $cw; $cy = [math]::Floor($i / $Cols) * $ch
    $bb = [SliceUtil]::Bounds($bmp, [Drawing.Rectangle]::new($cx, $cy, $cw, $ch), 16)
    if ($bb.IsEmpty) { "клетка $k пустая"; continue }
    $side = [math]::Max($bb.Width, $bb.Height)
    $inner = [int]($Size * (1 - 2 * $Margin)); $scale = $inner / $side
    $w = [int]($bb.Width * $scale); $h = [int]($bb.Height * $scale)
    $dst = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($dst)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.DrawImage($bmp, [Drawing.Rectangle]::new([int](($Size - $w) / 2), [int](($Size - $h) / 2), $w, $h), $bb, 'Pixel')
    $g.Dispose()
    $path = $Out[$k]; New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    $dst.Save($path, [Drawing.Imaging.ImageFormat]::Png); $dst.Dispose()
    "клетка $k -> $path"
}
$bmp.Dispose()
