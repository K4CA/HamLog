 # Get-ChildItem -Include bin,obj,.vs -Recurse -Force | Remove-Item -Recurse -Force
 
 # Self-elevate to Administrator if not already running as Admin
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    exit
}

# Set the target directory to the folder where this script is located
Set-Location -Path $PSScriptRoot

Write-Host "Cleaning bin, obj, and .vs folders in: $PSScriptRoot" -ForegroundColor Yellow

# Delete the build folders
Get-ChildItem -Path $PSScriptRoot -Include bin,obj,.vs -Recurse -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force

Write-Host "Cleanup complete!" -ForegroundColor Green
Pause
