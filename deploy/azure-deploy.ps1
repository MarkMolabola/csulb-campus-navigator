<#
.SYNOPSIS
  Publishes the Campus Navigator web app and deploys it to Azure App Service (Linux, .NET 10).

.DESCRIPTION
  First run: creates the resource group, App Service plan and web app, then deploys.
  Later runs: skips anything that already exists and just redeploys the new build.

  Requires the Azure CLI (https://aka.ms/installazurecliwindows) and `az login` first.

.EXAMPLE
  ./deploy/azure-deploy.ps1 -AppName csulb-campus-navigator
  ./deploy/azure-deploy.ps1 -AppName csulb-campus-navigator -Sku B1 -Location westus2
#>
param(
    # Becomes https://<AppName>.azurewebsites.net, so it must be unique across Azure (letters, digits, hyphens).
    [Parameter(Mandatory = $true)][string]$AppName,
    [string]$ResourceGroup = "campus-navigator-rg",
    # Azure for Students only allows some regions; list yours with:
    #   az policy assignment list --query "[].parameters.listOfAllowedLocations.value"
    [string]$Location = "westus",
    # F1 = free (sleeps when idle, 60 CPU-min/day). B1 = basic, always on (uses student credit).
    [string]$Sku = "F1"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "DynamicNetworkProj.Web/DynamicNetworkProj.Web.csproj"
$out = Join-Path $root "artifacts/publish"
$zip = Join-Path $root "artifacts/campus-navigator.zip"
$plan = "$AppName-plan"
$runtime = "DOTNETCORE:10.0"

function Invoke-Az {
    # Runs az and stops the script if it fails (az is a native exe, so $ErrorActionPreference doesn't catch it).
    # az prints progress warnings on stderr; PowerShell 5.1 would treat those as errors, so judge by exit code only.
    $ErrorActionPreference = "Continue"
    & az @args --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

Write-Host "== 1/4 Checking Azure sign-in" -ForegroundColor Cyan
$account = az account list --query "[?isDefault].name" -o tsv
if (-not $account) { throw "Not signed in. Run 'az login' first." }
Write-Host "Using subscription: $account"

Write-Host "== 2/4 Publishing the web app (Release)" -ForegroundColor Cyan
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish $project -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if (Test-Path $zip) { Remove-Item -Force $zip }
# The Linux host needs forward-slash paths inside the zip. Compress-Archive and ZipFile in Windows PowerShell 5.1
# write backslashes, so use the tar.exe that ships with Windows 10+ (it writes standard zip paths).
tar.exe -a -c -f $zip -C $out *
if ($LASTEXITCODE -ne 0) { throw "creating the zip failed" }

Write-Host "== 3/4 Creating Azure resources (skipped if they exist)" -ForegroundColor Cyan
if ((az group exists --name $ResourceGroup) -ne "true") {
    Invoke-Az group create --name $ResourceGroup --location $Location -o none
}
# "list" queries return nothing instead of an error when the resource doesn't exist yet
# (PowerShell 5.1 would turn az's "not found" message into a terminating error).
$existingPlan = az appservice plan list --resource-group $ResourceGroup --query "[?name=='$plan'].name" -o tsv
if (-not $existingPlan) {
    Invoke-Az appservice plan create --name $plan --resource-group $ResourceGroup --location $Location --sku $Sku --is-linux -o none
}
$existingApp = az webapp list --resource-group $ResourceGroup --query "[?name=='$AppName'].name" -o tsv
if (-not $existingApp) {
    Invoke-Az webapp create --name $AppName --resource-group $ResourceGroup --plan $plan --runtime $runtime -o none
}
# Blazor Server keeps a live connection per visitor: WebSockets on, and sticky sessions (ARR affinity) on.
Invoke-Az webapp config set --name $AppName --resource-group $ResourceGroup --web-sockets-enabled true -o none
Invoke-Az webapp update --name $AppName --resource-group $ResourceGroup --client-affinity-enabled true --https-only true -o none

Write-Host "== 4/4 Deploying" -ForegroundColor Cyan
Invoke-Az webapp deploy --name $AppName --resource-group $ResourceGroup --src-path $zip --type zip -o none

$url = "https://$AppName.azurewebsites.net"
Write-Host "Done: $url" -ForegroundColor Green
