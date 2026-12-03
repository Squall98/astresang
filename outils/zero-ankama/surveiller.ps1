<#
.SYNOPSIS
  Relève tout ce qui sort du PC pendant une séance de jeu (zéro Ankama, étape D0-01).

.DESCRIPTION
  Lance en même temps, jusqu'à l'arrêt :
    - pktmon : capture des paquets sur les cartes réseau (en-têtes et début des paquets) ;
    - une trace ETW : Kernel-Network (qui envoie quoi à qui, par programme), DNS-Client
      (quel programme demande quel nom) et Kernel-Process (programmes lancés pendant la séance).
  Puis convertit les deux fichiers et lance analyser_capture.py, qui ne garde que les programmes
  du projet (tout ce qui tourne depuis E:\, plus crashpad_handler et UnityCrashHandler64) et
  écrit RESUME.md et capture-filtree.pcapng.

  Droits administrateur obligatoires (pktmon et la trace du noyau les demandent).

.PARAMETER Sortie
  Dossier de la séance (créé). Par défaut : captures\<date> à côté du script.

.PARAMETER Duree
  Durée en secondes. 0 (par défaut) : jusqu'à ce qu'un fichier STOP apparaisse dans le dossier
  de la séance, ou Ctrl+C.

.PARAMETER TaillePaquet
  Octets gardés par paquet (512 par défaut : en-têtes, DNS, début du TLS).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File surveiller.ps1 -Sortie <dossier>\essais\seance-normale
  (puis, d'une autre fenêtre : New-Item <dossier>\essais\seance-normale\STOP)
#>
param(
    [string]$Sortie = "",
    [int]$Duree = 0,
    [int]$TaillePaquet = 512
)

# « Continue » : sous Windows PowerShell 5.1, la moindre ligne d'erreur d'un programme (pktmon,
# logman) arrêterait tout avec « Stop ». Les codes de sortie sont vérifiés à la main.
$ErrorActionPreference = "Continue"
$ici = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Sortie) { $Sortie = Join-Path $ici ("captures\" + (Get-Date -Format "yyyy-MM-dd_HHmmss")) }

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host "Il faut lancer ce script en administrateur (pktmon et la trace du noyau)." -ForegroundColor Red
    exit 2
}

New-Item -ItemType Directory -Force -Path $Sortie | Out-Null
$Sortie = (Resolve-Path $Sortie).Path
$etw = Join-Path $Sortie "etw.etl"
$pkt = Join-Path $Sortie "paquets.etl"
$session = "ZeroAnkama"

# Lecteurs : la trace donne les chemins en \Device\HarddiskVolumeN\..., on garde la table pour l'analyse.
Add-Type -Namespace ZeroAnkama -Name Natif -MemberDefinition @'
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern uint QueryDosDevice(string lpDeviceName, System.Text.StringBuilder lpTargetPath, int ucchMax);
'@
$lecteurs = @{}
foreach ($l in [IO.DriveInfo]::GetDrives()) {
    $nom = $l.Name.Substring(0, 2)
    $sb = New-Object System.Text.StringBuilder 512
    if ([ZeroAnkama.Natif]::QueryDosDevice($nom, $sb, 512) -gt 0) { $lecteurs[$sb.ToString()] = $nom }
}
$lecteurs | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $Sortie "lecteurs.json")

function Get-Programmes {
    # Nom et chemin de tout ce qui tourne ; la ligne de commande seulement pour les programmes du projet.
    Get-CimInstance Win32_Process | ForEach-Object {
        $chemin = $_.ExecutablePath
        $projet = ($chemin -and $chemin.StartsWith("E:\", [StringComparison]::OrdinalIgnoreCase)) -or
                  ($_.Name -in @("crashpad_handler.exe", "UnityCrashHandler64.exe", "Dofus.exe"))
        [pscustomobject]@{
            pid      = $_.ProcessId
            parent   = $_.ParentProcessId
            nom      = $_.Name
            chemin   = $chemin
            commande = $(if ($projet) { $_.CommandLine } else { $null })
        }
    }
}

# Fournisseurs de la trace (nom, mots-clés, niveau).
$prov = Join-Path $Sortie "fournisseurs.txt"
@(
    '"Microsoft-Windows-Kernel-Network" 0xFFFFFFFFFFFFFFFF 0x4',
    '"Microsoft-Windows-DNS-Client" 0xFFFFFFFFFFFFFFFF 0x4',
    '"Microsoft-Windows-Kernel-Process" 0x10 0x4'
) | Set-Content -Encoding ASCII $prov

# Une séance restée ouverte (script interrompu) empêcherait de démarrer.
& logman stop $session -ets 2>$null | Out-Null
& pktmon stop 2>$null | Out-Null

$debut = Get-Date
Get-Programmes | ConvertTo-Json -Depth 3 | Set-Content -Encoding UTF8 (Join-Path $Sortie "programmes-debut.json")

$sortieLogman = & logman start $session -ets -o $etw -pf $prov -bs 1024 -nb 64 512 2>&1
if ($LASTEXITCODE -ne 0) { throw "logman : $sortieLogman" }
try {
    $sortiePkt = & pktmon start --capture --comp nics --pkt-size $TaillePaquet --file-name $pkt --file-size 2048 --log-mode multi-file 2>&1
    if ($LASTEXITCODE -ne 0) { throw "pktmon : $sortiePkt" }

    Set-Content -Encoding UTF8 (Join-Path $Sortie "EN-COURS") ("Séance commencée le " + $debut.ToString("dd/MM/yyyy HH:mm:ss"))
    Write-Host "Surveillance en cours dans $Sortie"
    if ($Duree -gt 0) { Write-Host "Arrêt dans $Duree s." } else { Write-Host "Arrêt : créer le fichier STOP dans ce dossier (ou Ctrl+C)." }

    $stop = Join-Path $Sortie "STOP"
    $vus = @{}
    while ($true) {
        Start-Sleep -Milliseconds 1000
        # Les programmes qui ne vivent que quelques secondes, au cas où la trace les rate.
        foreach ($p in Get-Programmes) { if (-not $vus.ContainsKey("$($p.pid)|$($p.nom)")) { $vus["$($p.pid)|$($p.nom)"] = $p } }
        if (Test-Path $stop) { break }
        if ($Duree -gt 0 -and ((Get-Date) - $debut).TotalSeconds -ge $Duree) { break }
    }
    $vus.Values | ConvertTo-Json -Depth 3 | Set-Content -Encoding UTF8 (Join-Path $Sortie "programmes-vus.json")
}
finally {
    & pktmon stop 2>&1 | Out-Null
    & logman stop $session -ets 2>&1 | Out-Null
    Remove-Item -ErrorAction SilentlyContinue (Join-Path $Sortie "EN-COURS")
}
$fin = Get-Date
@{ debut = $debut.ToString("o"); fin = $fin.ToString("o"); duree_s = [int]($fin - $debut).TotalSeconds } |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $Sortie "seance.json")

Write-Host "Conversion des fichiers..."
# multi-file : pktmon numérote les fichiers (paquets1.etl, paquets2.etl...).
Get-ChildItem $Sortie -Filter "paquets*.etl" | ForEach-Object {
    & pktmon etl2pcap $_.FullName -o ($_.FullName -replace '\.etl$', '.pcapng') 2>&1 | Out-Null
}
& tracerpt $etw -o (Join-Path $Sortie "etw.xml") -of XML -y 2>&1 | Out-Null

$python = "C:\Program Files\Python314\python.exe"
& $python -I (Join-Path $ici "analyser_capture.py") --dossier $Sortie
Write-Host "Fini : $Sortie\RESUME.md"
