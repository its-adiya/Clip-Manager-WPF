# Optional real decoder test with Windows' local voice, FFmpeg and cached models.
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot '..\artifacts\speech'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$wave = [System.IO.Path]::GetFullPath((Join-Path $folder 'speech.wav'))
$fixture = [System.IO.Path]::GetFullPath((Join-Path $folder 'speech.mp4'))
Add-Type -AssemblyName System.Speech
$voice = [System.Speech.Synthesis.SpeechSynthesizer]::new()
try {
    $voice.SetOutputToWaveFile($wave)
    $voice.Speak('The library is open every morning. Today we are going to organize our video clips and prepare a new collection.')
} finally {
    $voice.Dispose()
}
& ffmpeg -hide_banner -loglevel error -y -f lavfi -i 'color=c=black:s=160x90:r=15' -i $wave -shortest -c:v libx264 -pix_fmt yuv420p -threads 2 -c:a aac -ar 48000 -ac 2 $fixture
if ($LASTEXITCODE -ne 0) { throw 'Unable to create the speech fixture.' }
$previous = $env:CLIPS_SPEECH_FIXTURE
try {
    $env:CLIPS_SPEECH_FIXTURE = $fixture
    dotnet run --project "$PSScriptRoot" -c Release -- transcription
    if ($LASTEXITCODE -ne 0) { throw 'Speech checks failed.' }
} finally {
    $env:CLIPS_SPEECH_FIXTURE = $previous
}
