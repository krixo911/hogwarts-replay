$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$images=[System.Collections.Generic.List[byte[]]]::new()
$sizes=@(16,24,32,48,64,128,256)
foreach($s in $sizes){
    $bmp=[System.Drawing.Bitmap]::new($s,$s,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g=[System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode=[System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.ScaleTransform($s/256.0,$s/256.0)
    $g.Clear([System.Drawing.Color]::Transparent)
    $path=[System.Drawing.Drawing2D.GraphicsPath]::new()
    foreach($corner in @(@(5,5,180),@(157,5,270),@(157,157,0),@(5,157,90))) {
        $path.AddArc([int]$corner[0],[int]$corner[1],94,94,[int]$corner[2],90)
    }
    $path.CloseFigure()
    $bounds=[System.Drawing.Rectangle]::new(0,0,256,256)
    $bg=[System.Drawing.Drawing2D.LinearGradientBrush]::new($bounds,[System.Drawing.Color]::FromArgb(28,66,93),[System.Drawing.Color]::FromArgb(8,13,32),70.0)
    $gold=[System.Drawing.Drawing2D.LinearGradientBrush]::new($bounds,[System.Drawing.Color]::FromArgb(255,243,187),[System.Drawing.Color]::FromArgb(207,134,50),85.0)
    $outline=[System.Drawing.Pen]::new($gold,5.0)
    $ring=[System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(120,105,195,206),3.5)
    $g.FillPath($bg,$path)
    $g.DrawPath($outline,$path)
    $g.DrawArc($ring,44,37,168,168,161,218)
    $g.DrawArc($outline,62,55,132,132,188,164)
    $star=[System.Drawing.Point[]]@(
        [System.Drawing.Point]::new(128,23),[System.Drawing.Point]::new(137,54),
        [System.Drawing.Point]::new(164,62),[System.Drawing.Point]::new(137,70),
        [System.Drawing.Point]::new(128,98),[System.Drawing.Point]::new(119,70),
        [System.Drawing.Point]::new(92,62),[System.Drawing.Point]::new(119,54))
    $g.FillPolygon($gold,$star)
    $tri=[System.Drawing.Point[]]@([System.Drawing.Point]::new(108,101),[System.Drawing.Point]::new(108,164),[System.Drawing.Point]::new(165,132))
    $g.FillPolygon([System.Drawing.Brushes]::Ivory,$tri)
    foreach($mirror in @(0,1)){
        $saved=$g.Save()
        if($mirror){$g.TranslateTransform(256,0);$g.ScaleTransform(-1,1)}
        $book=[System.Drawing.Drawing2D.GraphicsPath]::new()
        $book.AddBezier(36,146,71,146,110,166,128,187)
        $book.AddLine(128,187,128,212)
        $book.AddBezier(128,212,104,190,36,184,36,184)
        $book.CloseFigure()
        $g.FillPath($gold,$book)
        $g.DrawBezier($outline,29,197,73,197,106,211,128,224)
        $g.Restore($saved)
        $book.Dispose()
    }
    $g.Dispose()
    $stream=[IO.MemoryStream]::new()
    $bmp.Save($stream,[System.Drawing.Imaging.ImageFormat]::Png)
    $images.Add($stream.ToArray())
    foreach($obj in @($stream,$bmp,$path,$gold,$outline,$bg,$ring)){$obj.Dispose()}
}
$ico=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot '..\Player\replay.ico')))
try{
    $ico.Write([uint16]0);$ico.Write([uint16]1);$ico.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    for($i=0;$i -lt $sizes.Count;$i++){
        $dim=[byte]($sizes[$i]%256)
        $ico.Write($dim);$ico.Write($dim);$ico.Write([uint16]0);$ico.Write([uint16]1);$ico.Write([uint16]32)
        $ico.Write([uint32]$images[$i].Length);$ico.Write([uint32]$offset);$offset+=$images[$i].Length
    }
    foreach($png in $images){$ico.Write($png)}
}finally{$ico.Dispose()}
