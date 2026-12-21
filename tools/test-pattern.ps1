# Full-screen test pattern for checking the keyboard sync (press Esc to close early).
#  0-5 s   left half red, right half blue
#  5-12 s  green bar sweeping left -> right on black
# 12-18 s  whole screen cycling through the rainbow
# 18-22 s  movie-style letterbox: black bars top and bottom, orange picture in the middle
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = 'None'
$form.WindowState = 'Maximized'
$form.TopMost = $true
$form.BackColor = [System.Drawing.Color]::Black
$form.KeyPreview = $true
$form.Add_KeyDown({ if ($_.KeyCode -eq 'Escape') { $form.Close() } })
$prop = [System.Windows.Forms.Control].GetProperty('DoubleBuffered', [System.Reflection.BindingFlags]'NonPublic,Instance')
$prop.SetValue($form, $true, $null)

$clock = [System.Diagnostics.Stopwatch]::StartNew()
$form.Add_Paint({
    param($s, $e)
    $g = $e.Graphics
    $w = $form.ClientSize.Width; $h = $form.ClientSize.Height
    $t = $clock.Elapsed.TotalSeconds
    if ($t -lt 5) {
        $g.FillRectangle([System.Drawing.Brushes]::Red, 0, 0, [int]($w / 2), $h)
        $g.FillRectangle([System.Drawing.Brushes]::Blue, [int]($w / 2), 0, $w - [int]($w / 2), $h)
    } elseif ($t -lt 12) {
        $g.Clear([System.Drawing.Color]::Black)
        $bw = [int]($w / 8)
        $x = [int](($t - 5) / 7 * ($w + $bw)) - $bw
        $g.FillRectangle([System.Drawing.Brushes]::Lime, $x, 0, $bw, $h)
    } elseif ($t -lt 18) {
        $hue = (($t - 12) * 60) % 360
        $c = $hue / 60; $x = 1 - [math]::Abs($c % 2 - 1)
        $r = 0; $gg = 0; $b = 0
        switch ([int][math]::Floor($c)) { 0 { $r = 1; $gg = $x } 1 { $r = $x; $gg = 1 } 2 { $gg = 1; $b = $x } 3 { $gg = $x; $b = 1 } 4 { $r = $x; $b = 1 } default { $r = 1; $b = $x } }
        $g.Clear([System.Drawing.Color]::FromArgb([int]($r * 255), [int]($gg * 255), [int]($b * 255)))
    } elseif ($t -lt 22) {
        $g.Clear([System.Drawing.Color]::Black)
        $bar = [int]($h * 0.2)
        $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 120, 0))
        $g.FillRectangle($brush, 0, $bar, $w, $h - 2 * $bar)
        $brush.Dispose()
    } else {
        $form.Close()
    }
})
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 15
$timer.Add_Tick({ $form.Invalidate() })
$timer.Start()
[void]$form.ShowDialog()
$timer.Dispose()
