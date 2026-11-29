# Нарезка листа светящихся эффектов (MoteGlow, аддитивный): клетка -> квадрат Size, цвет умножен на альфу.
# -Round: растянуть клетку до круга (знак, нарисованный в перспективе, -> вид сверху).
param([string]$Sheet, [int]$Cols, [int]$Rows = 1, [int]$Size = 512, [hashtable]$Out, [int[]]$Round = @(), [double]$Margin = 0.04)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class GlowUtil {
  public static Rectangle Bounds(Bitmap b, Rectangle cell, int thr) {
    cell.Intersect(new Rectangle(0,0,b.Width,b.Height));
    var d=b.LockBits(cell,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    int minX=int.MaxValue,minY=int.MaxValue,maxX=-1,maxY=-1; byte[] row=new byte[cell.Width*4];
    for(int y=0;y<cell.Height;y++){ Marshal.Copy(d.Scan0+y*d.Stride,row,0,row.Length);
      for(int x=0;x<cell.Width;x++){ int i=x*4; int v=Math.Max(row[i],Math.Max(row[i+1],row[i+2]))*row[i+3]/255;
        if(v>thr){ if(x<minX)minX=x; if(x>maxX)maxX=x; if(y<minY)minY=y; if(y>maxY)maxY=y; } } }
    b.UnlockBits(d);
    return maxX<0?Rectangle.Empty:new Rectangle(cell.X+minX,cell.Y+minY,maxX-minX+1,maxY-minY+1);
  }
  public static void Premultiply(Bitmap b) {
    var r=new Rectangle(0,0,b.Width,b.Height); var d=b.LockBits(r,ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
    byte[] buf=new byte[d.Stride*b.Height]; Marshal.Copy(d.Scan0,buf,0,buf.Length);
    for(int i=0;i<buf.Length;i+=4){ int a=buf[i+3]; int B=buf[i]*a/255,G=buf[i+1]*a/255,R=buf[i+2]*a/255;
      buf[i]=(byte)B; buf[i+1]=(byte)G; buf[i+2]=(byte)R; buf[i+3]=(byte)Math.Max(R,Math.Max(G,B)); }
    Marshal.Copy(buf,0,d.Scan0,buf.Length); b.UnlockBits(d);
  }
}
"@
$s0 = [Drawing.Bitmap]::new($Sheet)
$src = $s0.Clone([Drawing.Rectangle]::new(0,0,$s0.Width,$s0.Height), [Drawing.Imaging.PixelFormat]::Format32bppArgb); $s0.Dispose()
$cw = [math]::Ceiling($src.Width / $Cols); $ch = [math]::Ceiling($src.Height / $Rows)
foreach ($k in $Out.Keys) {
    $i = [int]$k - 1
    $bb = [GlowUtil]::Bounds($src, [Drawing.Rectangle]::new(($i % $Cols) * $cw, [math]::Floor($i / $Cols) * $ch, $cw, $ch), 3)
    if ($bb.IsEmpty) { "клетка $k пустая"; continue }
    $in = [int]($Size * (1 - 2 * $Margin))
    if ($Round -contains [int]$k) { $w = $in; $h = $in } else { $sc = $in / [math]::Max($bb.Width, $bb.Height); $w = [int]($bb.Width * $sc); $h = [int]($bb.Height * $sc) }
    $dst = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($dst); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($src, [Drawing.Rectangle]::new([int](($Size - $w) / 2), [int](($Size - $h) / 2), $w, $h), $bb, 'Pixel'); $g.Dispose()
    [GlowUtil]::Premultiply($dst)
    $p = $Out[$k]; New-Item -ItemType Directory -Force (Split-Path $p) | Out-Null; $dst.Save($p, [Drawing.Imaging.ImageFormat]::Png); $dst.Dispose()
    "$k : $($bb.Width)x$($bb.Height)"
}
$src.Dispose()
