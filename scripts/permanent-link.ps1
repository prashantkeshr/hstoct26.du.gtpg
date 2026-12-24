# Gives this PC an address that never changes, such as https://pc.dhurta.com
# Needs the domain's DNS to be managed by Cloudflare (free). Run it once, then restart Dhurta Host.
param([Parameter(Mandatory)][string]$Hostname, [string]$Name = 'dhurta-pc')
$ErrorActionPreference = 'Stop'

$exe = 'C:\Program Files\DhurtaHost\cloudflared.exe'
if (-not (Test-Path $exe)) { $exe = (Get-Command cloudflared -ErrorAction Stop).Source }
if ($Hostname -notmatch '^[a-z0-9-]+(\.[a-z0-9-]+)+$') { throw "Not a host name: $Hostname" }

function Invoke-Cloudflared { & $exe @args; if ($LASTEXITCODE -ne 0) { throw "cloudflared stopped: $($args -join ' ')" } }

if (-not (Test-Path "$env:USERPROFILE\.cloudflared\cert.pem")) { Invoke-Cloudflared tunnel login }   # opens your browser
$existing = (Invoke-Cloudflared tunnel list --output json | ConvertFrom-Json) | Where-Object name -eq $Name
if (-not $existing) { Invoke-Cloudflared tunnel create $Name; $existing = (Invoke-Cloudflared tunnel list --output json | ConvertFrom-Json) | Where-Object name -eq $Name }
Invoke-Cloudflared tunnel route dns $Name $Hostname

$folder = "$env:APPDATA\DhurtaHost\tunnel"
New-Item -ItemType Directory -Force $folder | Out-Null
@"
tunnel: $($existing.id)
credentials-file: $env:USERPROFILE\.cloudflared\$($existing.id).json
ingress:
  - hostname: $Hostname
    service: http://localhost:8765
  - service: http_status:404
"@ | Set-Content "$folder\config.yml" -Encoding ascii

"Done. Quit Dhurta Host from the tray and open it again. Your address is https://$Hostname"
"To go back to temporary links, delete $folder\config.yml"
