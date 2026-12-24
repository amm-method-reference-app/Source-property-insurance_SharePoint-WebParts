# Deploys the farm solution to a SharePoint 2010 farm with the SharePoint 2010 Management Shell snap-in.
# NOT RUN: no SharePoint is installed on the authoring machine. Cmdlet names below are the documented SharePoint 2010
# administration cmdlets as the author knows them; they were not checked against this machine. Read before running.
# Run in an elevated "SharePoint 2010 Management Shell" as a farm administrator, on a TEST farm.
# Usage:
#   scripts\install-sharepoint.ps1 -Package C:\PropertyInsurance\package\PropertyInsurance.wsp -WebApplication http://localhost -SiteUrl http://localhost
#   scripts\install-sharepoint.ps1 -Retract -WebApplication http://localhost -ConfirmPhrase "RETRACT PROPERTY INSURANCE"
param(
    [string]$Package = '',
    [string]$WebApplication = 'http://localhost',
    [string]$SiteUrl = 'http://localhost',
    [string]$SolutionName = 'PropertyInsurance.wsp',
    [switch]$Retract,
    [string]$ConfirmPhrase = ''
)
$ErrorActionPreference = 'Stop'
if ((Get-PSSnapin -Name Microsoft.SharePoint.PowerShell -ErrorAction SilentlyContinue) -eq $null) {
    Add-PSSnapin Microsoft.SharePoint.PowerShell
}
if ($Retract) {
    if ($ConfirmPhrase -ne 'RETRACT PROPERTY INSURANCE') { throw 'Refused: pass -ConfirmPhrase "RETRACT PROPERTY INSURANCE" to remove the solution.' }
    Uninstall-SPSolution -Identity $SolutionName -WebApplication $WebApplication -Confirm:$false
    Remove-SPSolution -Identity $SolutionName -Confirm:$false
    exit 0
}
if (-not $Package -or -not (Test-Path $Package)) { throw 'Pass -Package with the path to the built .wsp.' }
Add-SPSolution -LiteralPath $Package
Install-SPSolution -Identity $SolutionName -GACDeployment -WebApplication $WebApplication
Write-Output 'Wait until the deployment finishes (Get-SPSolution), then activate the features:'
Write-Output "  Enable-SPFeature -Identity <PI_WEBPARTS_FEATURE_GUID> -Url $SiteUrl"
Write-Output "  Enable-SPFeature -Identity <PI_TIMERJOB_FEATURE_GUID> -Url $WebApplication   (after the settings file exists)"
Write-Output 'Then add the "Property Insurance (training)" web parts to a web part page and add the connection string and appSettings to the web application web.config (docs/INSTALL.md).'
