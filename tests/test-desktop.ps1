# A full-screen window of coloured stripes. Every 2 seconds the colours move and a 1-second
# tone plays, so a test can check the picture, the sound and whether they are in step.
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$rate = 48000
$stream = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $stream
$ascii = [Text.Encoding]::ASCII
$w.Write($ascii.GetBytes("RIFF")); $w.Write([int](36 + $rate * 2)); $w.Write($ascii.GetBytes("WAVEfmt "))
$w.Write([int]16); $w.Write([int16]1); $w.Write([int16]1)
$w.Write([int]$rate); $w.Write([int]($rate * 2)); $w.Write([int16]2); $w.Write([int16]16)
$w.Write($ascii.GetBytes("data")); $w.Write([int]($rate * 2))
for ($i = 0; $i -lt $rate; $i++) { $w.Write([int16](9000 * [Math]::Sin($i * 2 * [Math]::PI * 440 / $rate))) }
$stream.Position = 0
$tone = New-Object System.Media.SoundPlayer $stream
$tone.Load()

$form = New-Object System.Windows.Forms.Form -Property @{ FormBorderStyle = "None"; WindowState = "Maximized"; Text = "Stripes" }
$colours = "Red", "Yellow", "Lime", "Blue", "White", "Magenta" | ForEach-Object {
    New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromName($_))
}
$script:shift = 0
$form.Add_Paint({
    param($s, $e)
    for ($i = 0; $i * 50 -lt $form.Width; $i++) {
        $e.Graphics.FillRectangle($colours[($i + $script:shift) % 6], $i * 50, 0, 50, $form.Height)
    }
})
$timer = New-Object System.Windows.Forms.Timer -Property @{ Interval = 2000 }
$timer.Add_Tick({
    $script:shift++
    $form.Refresh()
    $tone.Play()
    Add-Content "$env:TEMP\stripes.log" ([DateTime]::UtcNow.Ticks)
})
$timer.Start()
[System.Windows.Forms.Application]::Run($form)
