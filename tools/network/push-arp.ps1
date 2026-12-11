# Sends this server's ARP table (IP -> MAC) to the intranet so Cortex > Network can show MAC addresses for
# phones, cameras and other devices the scanner (inside Docker) cannot see itself.
# Runs as the Windows scheduled task "Intranet - Network ARP push" every 15 minutes.
# The key is shown under Cortex > Network > Scan settings; the task reads it from -KeyFile
# (default C:\ProgramData\Intranet\network-arp.key, readable by Administrators and SYSTEM only).
param(
  [string]$Key,
  [string]$KeyFile = 'C:\ProgramData\Intranet\network-arp.key',
  [string]$Api = 'http://localhost:5143/api/network/arp'
)
if (-not $Key) { $Key = (Get-Content -Raw -Path $KeyFile).Trim() }
$arp = (arp -a | Out-String)
Invoke-RestMethod -Method Post -Uri $Api -Headers @{ 'X-Network-Key' = $Key } -ContentType 'text/plain' -Body $arp
