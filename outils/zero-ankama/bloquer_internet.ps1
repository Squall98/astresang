# Bloque toute sortie vers Internet pour le serveur, le launcher, le Studio et le jeu d'Astresang (pare-feu de Windows).
# À lancer par le responsable, en administrateur :
#   powershell -ExecutionPolicy Bypass -File outils\zero-ankama\bloquer_internet.ps1
#   powershell -ExecutionPolicy Bypass -File outils\zero-ankama\bloquer_internet.ps1 -Retirer
# Bloque TOUS les programmes .exe de E: (relancer après de nouvelles compilations : il n'ajoute que les nouveaux).
# Le jeu local continue de marcher : le trafic interne du PC (127.0.0.1) n'est jamais filtré par le pare-feu.
# Les amis qui se connectent au serveur ne sont pas gênés : seules les connexions que le serveur ouvrirait lui-même
# vers l'extérieur sont bloquées, pas les réponses aux joueurs.
# Relancer le script après la création de nouveaux ateliers : il ajoute les programmes apparus, sans doublon.
param([switch]$Retirer)
$groupe = 'Astresang - zero envoi'

if ($Retirer) {
    Get-NetFirewallRule -Group $groupe -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    Set-NetFirewallProfile -All -LogBlocked False
    Unregister-ScheduledTask -TaskName 'Astresang - copie du journal du pare-feu' -Confirm:$false -ErrorAction SilentlyContinue
    auditpol /set /subcategory:"{0CCE9226-69AE-11D9-BED3-505054503030}" /failure:disable | Out-Null
    "Règles « $groupe » retirées, journal des blocages et audit coupés."
    return
}

# Seulement Internet : le réseau de la maison (192.168…, 10…, 172.16-31…), Tailscale (100.64-127…, fd…) et le PC
# lui-même restent ouverts, pour jouer en réseau local ou par Tailscale.
$internet = '0.0.0.0-9.255.255.255', '11.0.0.0-100.63.255.255', '100.128.0.0-126.255.255.255',
            '128.0.0.0-169.253.255.255', '169.255.0.0-172.15.255.255', '172.32.0.0-192.167.255.255',
            '192.169.0.0-223.255.255.255', '2000::/3'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    "Il faut une fenêtre en administrateur : clic droit sur PowerShell (ou Terminal) > « Exécuter en tant qu'administrateur »."
    exit 1
}

# TOUS les programmes de E: (demande du responsable : rien d'oublié), trouvés par « dir » (quelques secondes).
# Y compris le bot Discord (le bot Discord) : s'il doit parler à Discord, retirer sa règle à la main.
"Recherche de tous les programmes de E: ..."
$programmes = cmd /c 'dir "E:\*.exe" /s /b /a-d 2>nul'
"$(@($programmes).Count) programme(s) trouvé(s)."
$deja = @{}
Get-NetFirewallRule -Group $groupe -ErrorAction SilentlyContinue | Get-NetFirewallApplicationFilter |
    ForEach-Object { $deja[$_.Program.ToLower()] = $true }

$ajoutes = 0
$liste = @($programmes | Sort-Object -Unique)
$i = 0
foreach ($p in $liste) {
    $i++
    if ($i % 50 -eq 0) { Write-Progress -Activity 'Règles du pare-feu' -Status "$i / $($liste.Count)" -PercentComplete (100 * $i / $liste.Count) }
    if ($deja[$p.ToLower()]) { continue }
    New-NetFirewallRule -DisplayName "$groupe : $p" -Group $groupe -Direction Outbound -Action Block `
        -Program $p -Profile Any -RemoteAddress $internet | Out-Null
    $ajoutes++
}
"$ajoutes règle(s) ajoutée(s), $($deja.Count) déjà là. Groupe « $groupe » dans le pare-feu de Windows."

# Trace : le pare-feu note chaque paquet bloqué dans un journal lisible sans droits administrateur, pour que
# On repère toute tentative de sortie (outil de lecture : outils\zero-ankama\lire_blocages.py).
$dossier = 'C:\ProgramData\Astresang\pare-feu'
New-Item -ItemType Directory -Force $dossier | Out-Null
icacls $dossier /grant 'NT SERVICE\MpsSvc:(OI)(CI)M' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
Set-NetFirewallProfile -All -LogBlocked True -LogFileName "$dossier\pfirewall.log" -LogMaxSizeKilobytes 32767
"Journal des blocages : $dossier\pfirewall.log"

# Le pare-feu interdit la lecture de son journal aux non-administrateurs : une tâche (compte Système) en recopie une
# version lisible toutes les 5 minutes dans « lisible\ », que lit outils\zero-ankama\lire_blocages.py.
$lisible = "$dossier\lisible"
New-Item -ItemType Directory -Force $lisible | Out-Null
$copie = "Copy-Item -Force '$dossier\pfirewall.log*' '$lisible\'"
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -Command `"$copie`""
$declencheur = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)
Register-ScheduledTask -TaskName 'Astresang - copie du journal du pare-feu' -Action $action -Trigger $declencheur `
    -User 'NT AUTHORITY\SYSTEM' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName 'Astresang - copie du journal du pare-feu'
"Copie lisible du journal : $lisible (toutes les 5 min)."

# Trace avec le nom du programme : l'audit Windows note chaque connexion refusée (événement 5157, journal Sécurité).
auditpol /set /subcategory:"{0CCE9226-69AE-11D9-BED3-505054503030}" /failure:enable | Out-Null
"Audit des connexions refusées activé (événement 5157)."
