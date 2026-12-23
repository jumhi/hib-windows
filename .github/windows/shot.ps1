# One picture of the screen into a file.
param([string]$File)
. "$PSScriptRoot/common.ps1"
[void](Save-Screen $File)
