"""Versions d'Astresang : V1, V2… et retour en une commande (S9.35, IV.11, RF.19, MA.9).

    versions nouvelle -m "ce qui a changé"  nouvelle version Vn : étiquette du code + copie de tout le reste
    versions liste                          les versions, celle qui est en place, les sauvegardes d'avant retour
    versions retour Vn                      remet tout comme à Vn ; ce qui était en place est sauvegardé avant
    versions annuler                        défait le dernier retour (remet sa sauvegarde d'avant retour)
    versions verifier [Vn]                  relit les copies et contrôle leurs empreintes (SHA-256)
    versions place                          place prise par les copies, et ce qui pourrait partir

Options : --racine DOSSIER  racine du projet (par défaut celle de cet outil : outils\\versions\\..\\..)
          --config DOSSIER  où lire reglages.json et bases.json (par défaut à côté de cet outil)

Une version = l'étiquette Vn dans chaque dépôt de reglages.json, plus une copie compressée (zstd) de
chaque base de bases.json et de chaque fichier et dossier de reglages.json. Les copies vont dans
<racine>\\versions\\objets, une seule fois par contenu : deux versions qui ont la même base la partagent.
Rien n'est jamais effacé : un retour sauvegarde d'abord ce qui est en place (versions\\avant-retour).
"""
import argparse
import ctypes
import datetime
import hashlib
import importlib.util
import itertools
import json
import os
import re
import shutil
import sqlite3
import stat
import subprocess
import sys
from compression import zstd
from pathlib import Path

ICI = Path(__file__).resolve().parent
BLOC = 4 * 1024 * 1024
FORMAT = 1
NOM_VERSION = re.compile(r'^[vV]?(\d+)$')
ENTETE_SQLITE = b'SQLite format 3\x00'
COMPAGNONS_SQLITE = ('-wal', '-shm', '-journal')
_compteur = itertools.count(1)


class Refus(Exception):
    """Commande refusée : rien n'a été touché, ou tout a été remis comme avant."""


# ─── Petits outils ──────────────────────────────────────────────────────────

def maintenant():
    return datetime.datetime.now().astimezone().isoformat(timespec='seconds')


def date_lisible(iso):
    return datetime.datetime.fromisoformat(iso).strftime('%d/%m/%Y %H:%M')


def empreinte(chemin):
    h = hashlib.sha256()
    with open(chemin, 'rb') as f:
        while bloc := f.read(BLOC):
            h.update(bloc)
    return h.hexdigest()


def lisible(n):
    if n < 1024:
        return f'{n} octets'
    for unite in ('Ko', 'Mo', 'Go', 'To'):
        n /= 1024
        if n < 1024 or unite == 'To':
            return f'{n:.1f} {unite}'.replace('.', ',')


def lire_json(chemin):
    return json.loads(Path(chemin).read_text(encoding='utf-8'))


def ecrire_json(chemin, data):
    chemin = Path(chemin)
    chemin.parent.mkdir(parents=True, exist_ok=True)
    tmp = chemin.with_name(chemin.name + '.tmp')
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    os.replace(tmp, chemin)


def deplacer(source, destination):
    """Renommage sur le même disque (instantané). Échoue si un programme garde le fichier ouvert."""
    destination.parent.mkdir(parents=True, exist_ok=True)
    os.replace(source, destination)


def poser_fichier(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    if destination.exists() and not os.access(destination, os.W_OK):
        os.chmod(destination, stat.S_IREAD | stat.S_IWRITE)
    os.replace(source, destination)


def effacer_arbre(dossier, sans_erreur=False):
    """Efface un dossier de travail de l'outil, fichiers en lecture seule compris."""
    def forcer(fonction, chemin, _):
        os.chmod(chemin, stat.S_IREAD | stat.S_IWRITE)
        fonction(chemin)
    try:
        shutil.rmtree(dossier, onexc=forcer)
    except FileNotFoundError:
        pass
    except OSError:
        if not sans_erreur:
            raise


def est_sqlite(chemin):
    with open(chemin, 'rb') as f:
        return f.read(16) == ENTETE_SQLITE


def fichiers_de(dossier):
    return sorted((p for p in dossier.rglob('*') if p.is_file()), key=lambda p: p.relative_to(dossier).as_posix())


# ─── Git ────────────────────────────────────────────────────────────────────

def git(depot, *args, ok=(0,)):
    r = subprocess.run(['git', '-C', str(depot), *args], capture_output=True, stdin=subprocess.DEVNULL)
    if r.returncode not in ok:
        raise Refus(f'git {" ".join(args)} a échoué dans {depot} : {r.stderr.decode("utf-8", "replace").strip()}')
    return r.stdout.decode('utf-8', 'replace').strip()


def git_rc(depot, *args):
    r = subprocess.run(['git', '-C', str(depot), *args], capture_output=True, stdin=subprocess.DEVNULL)
    return r.returncode, r.stdout.decode('utf-8', 'replace').strip(), r.stderr.decode('utf-8', 'replace').strip()


def changements_suivis(depot):
    """Fichiers suivis par git et modifiés (ce qu'une version ne garderait pas)."""
    return git(depot, 'status', '--porcelain', '--untracked-files=no').splitlines()


def non_suivis(depot):
    return [l[3:] for l in git(depot, 'status', '--porcelain', '--untracked-files=normal').splitlines()
            if l.startswith('??')]


def position(depot):
    """(commit, branche ou None si hors branche)."""
    commit = git(depot, 'rev-parse', 'HEAD')
    rc, branche, _ = git_rc(depot, 'symbolic-ref', '-q', '--short', 'HEAD')
    return commit, (branche if rc == 0 else None)


def aller_a(depot, commit, branche):
    """Met le code sur ce commit : sur la branche si elle y est, sinon hors branche (rien ne bouge)."""
    if branche:
        rc, pointe, _ = git_rc(depot, 'rev-parse', '-q', '--verify', f'refs/heads/{branche}')
        if rc == 0 and pointe == commit:
            rc, _, err = git_rc(depot, 'switch', '-q', branche)
            if rc == 0:
                return branche
            if 'already' not in err and 'déjà' not in err:  # branche prise par une autre copie : hors branche
                raise Refus(f'impossible de remettre le code sur {branche} : {err}')
    git(depot, 'switch', '-q', '--detach', commit)
    return None


# ─── Windows : programmes lancés, verrou ────────────────────────────────────

def _kernel32():
    from ctypes import wintypes
    k32 = ctypes.WinDLL('kernel32', use_last_error=True)
    k32.OpenProcess.restype = wintypes.HANDLE
    k32.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    k32.QueryFullProcessImageNameW.argtypes = (wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR,
                                               ctypes.POINTER(wintypes.DWORD))
    k32.GetExitCodeProcess.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD))
    k32.CloseHandle.argtypes = (wintypes.HANDLE,)
    return k32, wintypes


def programmes_lances(dossiers):
    """(pid, chemin) des programmes lancés depuis un de ces dossiers : serveur, launcher, Studio, jeu."""
    if os.name != 'nt':
        return []
    k32, wintypes = _kernel32()
    psapi = ctypes.WinDLL('psapi')
    pids, taille = (wintypes.DWORD * 16384)(), wintypes.DWORD()
    if not psapi.EnumProcesses(pids, ctypes.sizeof(pids), ctypes.byref(taille)):
        return []
    prefixes = [os.path.normcase(str(d)).rstrip('\\/') + os.sep for d in dossiers]
    trouves = []
    for pid in pids[:taille.value // ctypes.sizeof(wintypes.DWORD)]:
        if pid in (0, os.getpid()):
            continue
        h = k32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not h:
            continue
        try:
            buf, n = ctypes.create_unicode_buffer(32768), wintypes.DWORD(32768)
            if k32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(n)):
                if any(os.path.normcase(buf.value).startswith(p) for p in prefixes):
                    trouves.append((pid, buf.value))
        finally:
            k32.CloseHandle(h)
    return trouves


def processus_vivant(pid):
    if os.name != 'nt':
        try:
            os.kill(pid, 0)
            return True
        except OSError:
            return False
    k32, wintypes = _kernel32()
    h = k32.OpenProcess(0x1000, False, pid)
    if not h:
        return ctypes.get_last_error() == 5  # accès refusé : il existe
    try:
        code = wintypes.DWORD()
        return bool(k32.GetExitCodeProcess(h, ctypes.byref(code))) and code.value == 259  # STILL_ACTIVE
    finally:
        k32.CloseHandle(h)


class Verrou:
    """Une seule commande des versions à la fois (un retour est toujours exclusif)."""
    def __init__(self, dossier):
        self.fichier = dossier / 'verrou.json'

    def __enter__(self):
        self.fichier.parent.mkdir(parents=True, exist_ok=True)
        try:
            fd = os.open(self.fichier, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        except FileExistsError:
            try:
                ancien = lire_json(self.fichier)
            except (OSError, ValueError):
                ancien = {}
            if ancien.get('pid') and processus_vivant(ancien['pid']):
                raise Refus(f'une autre commande des versions tourne (programme n° {ancien["pid"]}, '
                            f'depuis {ancien.get("depuis", "?")}) : réessaie quand elle aura fini')
            self.fichier.unlink(missing_ok=True)  # verrou d'une commande arrêtée net
            fd = os.open(self.fichier, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        with os.fdopen(fd, 'w', encoding='utf-8') as f:
            json.dump({'pid': os.getpid(), 'depuis': maintenant()}, f)
        return self

    def __exit__(self, *exc):
        self.fichier.unlink(missing_ok=True)


# ─── Le magasin des copies ──────────────────────────────────────────────────

class Magasin:
    """versions\\objets\\<sha256>.zst : chaque contenu une seule fois, compressé, vérifié."""
    def __init__(self, dossier, niveau):
        self.objets = dossier / 'objets'
        self.tmp = dossier / 'tmp'
        self.niveau = niveau

    def temporaire(self, suffixe):
        self.tmp.mkdir(parents=True, exist_ok=True)
        return self.tmp / f'{os.getpid()}-{next(_compteur)}{suffixe}'

    def lire_objet(self, nom):
        """(sha256, octets) du contenu décompressé de l'objet."""
        h, octets = hashlib.sha256(), 0
        with zstd.open(self.objets / nom, 'rb') as f:
            while bloc := f.read(BLOC):
                h.update(bloc)
                octets += len(bloc)
        return h.hexdigest(), octets

    def ranger(self, source):
        """Copie compressée d'un fichier ; (sha256, octets, objet). Copie relue avant d'être gardée."""
        self.objets.mkdir(parents=True, exist_ok=True)
        tmp = self.temporaire('.zst')
        h, octets = hashlib.sha256(), 0
        with open(source, 'rb') as src, zstd.open(tmp, 'wb', level=self.niveau) as dst:
            while bloc := src.read(BLOC):
                h.update(bloc)
                octets += len(bloc)
                dst.write(bloc)
        sha = h.hexdigest()
        nom = sha + '.zst'
        if (self.objets / nom).exists() and self._bon(nom, sha, octets):
            tmp.unlink()  # même contenu déjà gardé (et relu à l'instant)
        else:
            deplacer(tmp, self.objets / nom)
            if not self._bon(nom, sha, octets):
                raise Refus(f'la copie de {source} relue ne correspond pas (disque ?)')
        return sha, octets, nom

    def _bon(self, nom, sha, octets):
        try:
            return self.lire_objet(nom) == (sha, octets)
        except (OSError, zstd.ZstdError):
            return False

    def sortir(self, nom, sha, destination):
        """Décompresse un objet et contrôle son empreinte."""
        if not (self.objets / nom).is_file():
            raise Refus(f'copie introuvable : versions\\objets\\{nom}')
        h = hashlib.sha256()
        destination.parent.mkdir(parents=True, exist_ok=True)
        try:
            with zstd.open(self.objets / nom, 'rb') as src, open(destination, 'wb') as dst:
                while bloc := src.read(BLOC):
                    h.update(bloc)
                    dst.write(bloc)
        except zstd.ZstdError as e:
            raise Refus(f'copie abîmée : versions\\objets\\{nom} ({e})')
        if h.hexdigest() != sha:
            raise Refus(f'copie abîmée : versions\\objets\\{nom} (empreinte {h.hexdigest()[:12]}… '
                        f'au lieu de {sha[:12]}…)')


def copier_base(source, destination):
    """Copie cohérente d'une base SQLite, même si le serveur s'en sert (API de sauvegarde de SQLite)."""
    for suffixe in ('',) + COMPAGNONS_SQLITE:
        Path(str(destination) + suffixe).unlink(missing_ok=True)
    src = sqlite3.connect(source.as_uri() + '?mode=ro', uri=True)
    try:
        dst = sqlite3.connect(destination)
        try:
            src.backup(dst)
        finally:
            dst.close()
    finally:
        src.close()
    con = sqlite3.connect(destination)
    try:
        resultat = con.execute('PRAGMA quick_check').fetchone()[0]
    finally:
        con.close()
    for suffixe in COMPAGNONS_SQLITE:
        Path(str(destination) + suffixe).unlink(missing_ok=True)
    if resultat != 'ok':
        raise Refus(f'la copie de {source.name} est abîmée (contrôle SQLite : {resultat})')


# ─── Le projet ──────────────────────────────────────────────────────────────

class Projet:
    def __init__(self, racine, config):
        self.racine = Path(racine).resolve()
        self.reglages = lire_json(Path(config) / 'reglages.json')
        self.bases = lire_json(Path(config) / 'bases.json')['bases']
        self.dossier = self.racine / self.reglages.get('dossier_versions', 'versions')
        self.magasin = Magasin(self.dossier, self.reglages.get('niveau_zstd', 9))
        self.etat_fichier = self.dossier / 'etat.json'
        self.en_cours = self.dossier / 'retour-en-cours.json'

    # Ce qu'une version garde
    def elements(self):
        out = {}
        for sorte, liste in (('base', self.bases), ('fichier', self.reglages.get('fichiers', [])),
                             ('dossier', self.reglages.get('dossiers', []))):
            for e in liste:
                out[e['chemin']] = {'chemin': e['chemin'], 'sorte': sorte, 'nom': e.get('nom', '')}
        return out

    def depots(self):
        return self.reglages.get('depots', [])

    def chemin(self, relatif):
        return self.racine / relatif

    def dossiers_proteges(self, elements):
        tetes = {e['chemin'].split('/')[0] for e in elements} | {d['chemin'].split('/')[0] for d in self.depots()}
        return sorted(self.racine / t for t in tetes)

    # Manifestes
    def manifeste_version(self, nom):
        return self.dossier / nom / 'version.json'

    def versions(self):
        """Manifestes des versions, de la plus ancienne à la plus récente."""
        out = []
        if self.dossier.is_dir():
            for d in self.dossier.iterdir():
                m = re.fullmatch(r'V(\d+)', d.name)
                if m and (d / 'version.json').is_file():
                    out.append((int(m.group(1)), lire_json(d / 'version.json')))
        return [v for _, v in sorted(out, key=lambda x: x[0])]

    def sauvegardes(self):
        d = self.dossier / 'avant-retour'
        if not d.is_dir():
            return []
        return [lire_json(x / 'version.json') for x in sorted(d.iterdir()) if (x / 'version.json').is_file()]

    def etat(self):
        return lire_json(self.etat_fichier) if self.etat_fichier.is_file() else {}

    def noter(self, texte):
        self.dossier.mkdir(parents=True, exist_ok=True)
        with open(self.dossier / 'journal.log', 'a', encoding='utf-8') as f:
            f.write(f'{maintenant()}  {texte}\n')

    # Photographie : copie de chaque élément dans le magasin
    def photographier(self, elements, bavard=True):
        entrees = []
        for e in elements:
            chemin, entree = self.chemin(e['chemin']), dict(e)
            if e['sorte'] == 'dossier':
                if chemin.is_dir():
                    entree['etat'], entree['fichiers'] = 'present', []
                    for f in fichiers_de(chemin):
                        sha, octets, objet = self.magasin.ranger(f)
                        entree['fichiers'].append({'chemin': f.relative_to(chemin).as_posix(), 'sha256': sha,
                                                   'octets': octets, 'objet': objet})
                else:
                    entree['etat'] = 'absent'
            elif chemin.is_file():
                source = chemin
                if e['sorte'] == 'base' and chemin.stat().st_size and est_sqlite(chemin):
                    source = self.magasin.temporaire('.db')
                    copier_base(chemin, source)
                try:
                    sha, octets, objet = self.magasin.ranger(source)
                finally:
                    if source != chemin:
                        source.unlink(missing_ok=True)
                entree.update(etat='present', sha256=sha, octets=octets, objet=objet)
            else:
                entree['etat'] = 'absent'
            entrees.append(entree)
            if bavard:
                print(f'  {"copié " if entree["etat"] == "present" else "absent"}  {e["chemin"]}'
                      f'{"  (" + e["nom"] + ")" if e.get("nom") else ""}')
        return entrees

    def objets_de(self, manifeste):
        for e in manifeste['elements']:
            if e.get('etat') != 'present':
                continue
            if e['sorte'] == 'dossier':
                for f in e['fichiers']:
                    yield f['objet'], f['sha256'], f['octets']
            else:
                yield e['objet'], e['sha256'], e['octets']

    def taille_compressee(self, objets):
        total = 0
        for nom in objets:
            p = self.magasin.objets / nom
            total += p.stat().st_size if p.is_file() else 0
        return total


# ─── Contrôle d'anonymat des messages (ils partent dans les étiquettes du dépôt) ─

def traces_anonymat(texte):
    script = ICI.parent / 'anonymat' / 'anonymat.py'
    if not script.is_file():
        return []
    spec = importlib.util.spec_from_file_location('anonymat_versions', script)
    mod = importlib.util.module_from_spec(spec)
    sys.dont_write_bytecode = True  # pas de __pycache__ laissé dans outils\anonymat
    spec.loader.exec_module(mod)
    return mod.Detecteur().tout(texte.encode('utf-8'))


# ─── nouvelle ───────────────────────────────────────────────────────────────

def nouvelle(projet, message, sauf=None):
    message = (message or '').strip()
    if not message:
        raise Refus('dis ce qui a changé : versions nouvelle -m "…"')
    if traces := traces_anonymat(message):
        raise Refus('le message part dans les étiquettes du dépôt et contient : ' + ', '.join(traces))
    with Verrou(projet.dossier):
        if projet.en_cours.exists():
            raise Refus('un retour a été interrompu : lance d\'abord « versions annuler » (voir retour-en-cours.json)')
        return _nouvelle(projet, message, sauf)


def _nouvelle(projet, message, sauf=None):
    depots = []
    for d in projet.depots():
        depot = projet.chemin(d['chemin'])
        if not (depot / '.git').exists():
            raise Refus(f'{d["chemin"]} n\'est pas un dépôt git')
        if modifs := changements_suivis(depot):
            if d['chemin'] not in (sauf or ()):
                raise Refus(f'{d["chemin"]} a des changements non enregistrés (commit) : une version ne garde que '
                            f'le code enregistré. Si c\'est le travail d\'une autre étape en cours : '
                            f'--sauf {d["chemin"]}.\n    ' + '\n    '.join(modifs[:15]))
            print(f'[versions] attention : {d["chemin"]} a {len(modifs)} changement(s) d\'une autre étape, pas dans '
                  f'la version : elle garde son dernier enregistrement.')
        if libres := non_suivis(depot):
            print(f'[versions] attention : {len(libres)} fichier(s) de {d["chemin"]} ne sont pas suivis par git '
                  f'et ne seront pas dans la version : ' + ', '.join(libres[:8]))
        commit, branche = position(depot)
        depots.append({'chemin': d['chemin'], 'commit': commit, 'branche': branche, 'depot': depot})

    numeros = [v['numero'] for v in projet.versions()]
    for d in depots:
        numeros += [int(t[1:]) for t in git(d['depot'], 'tag', '--list', 'V*').split() if re.fullmatch(r'V\d+', t)]
    numero = max(numeros, default=0) + 1
    nom = f'V{numero}'
    lances = programmes_lances(projet.dossiers_proteges(projet.elements().values()))
    if lances:
        print(f'[versions] le serveur ou le jeu tourne : les bases sont copiées telles quelles à cet instant.')

    print(f'[versions] {nom} : copie de ce qui est en place…')
    elements = projet.photographier(projet.elements().values())
    manifeste = {
        'format': FORMAT, 'type': 'version', 'nom': nom, 'numero': numero, 'date': maintenant(),
        'message': message,
        'depots': [{'chemin': d['chemin'], 'commit': d['commit'], 'branche': d['branche'], 'etiquette': nom}
                   for d in depots],
        'elements': elements,
    }
    poses = []
    try:
        for d in depots:
            git(d['depot'], 'tag', '-a', nom, d['commit'], '-m', f'{nom} : {message}')
            poses.append(d)
        ecrire_json(projet.manifeste_version(nom), manifeste)
    except Exception:
        for d in poses:  # étiquettes posées à l'instant par cette commande
            git_rc(d['depot'], 'tag', '-d', nom)
        raise
    ecrire_json(projet.etat_fichier, {'en_place': nom, 'depuis': manifeste['date'], 'par': 'nouvelle'})
    ecrire_versions_md(projet)
    projet.noter(f'nouvelle {nom} : {message}')
    siens = {o for o, _, _ in projet.objets_de(manifeste)}
    autres = {o for m in projet.versions() + projet.sauvegardes() if m['nom'] != nom for o, _, _ in projet.objets_de(m)}
    code = ', '.join(f'{d["chemin"]} {d["commit"][:7]}' + (f' ({d["branche"]})' if d['branche'] else '')
                     for d in depots)
    print(f'[versions] {nom} créée : {code} ; {len(elements)} éléments copiés, '
          f'{lisible(projet.taille_compressee(siens))} compressés dont '
          f'{lisible(projet.taille_compressee(siens - autres))} de neuf.')
    return 0


# ─── retour / annuler ───────────────────────────────────────────────────────

def charger_version(projet, cible):
    m = NOM_VERSION.match(cible.strip())
    if not m or not projet.manifeste_version(f'V{int(m.group(1))}').is_file():
        connues = ', '.join(v['nom'] for v in projet.versions()) or 'aucune'
        raise Refus(f'version « {cible} » inconnue (versions : {connues})')
    return lire_json(projet.manifeste_version(f'V{int(m.group(1))}'))


def retour(projet, manifeste):
    with Verrou(projet.dossier):
        return _retour(projet, manifeste)


def _retour(projet, manifeste):
    libelle = manifeste['nom']
    if projet.en_cours.exists():
        print('[versions] attention : le retour précédent avait été interrompu ; celui-ci remet tout d\'aplomb.')

    # 1. Contrôles : rien n'est touché tant que tout n'est pas prêt
    cibles = {e['chemin']: e for e in manifeste['elements']}
    for chemin, e in projet.elements().items():  # créé après cette version : mis de côté
        cibles.setdefault(chemin, dict(e, etat='absent'))
    cibles = list(cibles.values())
    depots = []
    for d in manifeste['depots']:
        depot = projet.chemin(d['chemin'])
        if not (depot / '.git').exists():
            raise Refus(f'{d["chemin"]} n\'est pas un dépôt git')
        if git_rc(depot, 'cat-file', '-e', d['commit'] + '^{commit}')[0]:
            raise Refus(f'le code de {libelle} ({d["commit"][:7]}) est introuvable dans {d["chemin"]}')
        if modifs := changements_suivis(depot):
            raise Refus(f'{d["chemin"]} a des changements non enregistrés : enregistre-les (commit) ou mets-les '
                        f'de côté (git stash) avant un retour.\n    ' + '\n    '.join(modifs[:15]))
        depots.append(dict(d, depot=depot))
    if lances := programmes_lances(projet.dossiers_proteges(cibles)):
        raise Refus('ferme d\'abord ces programmes (serveur, launcher, Studio ou jeu) :\n    '
                    + '\n    '.join(f'{c} (n° {p})' for p, c in lances))

    jeton = datetime.datetime.now().strftime('%Y%m%d-%H%M%S')
    while (projet.dossier / 'avant-retour' / jeton).exists():
        jeton += '-b'
    travail = projet.magasin.tmp / f'retour-{jeton}'
    dossier_sauvegarde = projet.dossier / 'avant-retour' / jeton
    try:
        return _appliquer(projet, manifeste, libelle, cibles, depots, jeton, travail, dossier_sauvegarde)
    finally:
        # Copies de travail de cette commande ; ce qui reste mis de côté (retour interrompu) est gardé.
        effacer_arbre(travail / 'nouveau', sans_erreur=True)
        if not any(p.is_file() for p in (travail / 'ancien').rglob('*')):
            effacer_arbre(travail, sans_erreur=True)


def _abandonner(projet, dossier_sauvegarde):
    """Retour refusé avant tout changement : la sauvegarde qui venait d'être prise ne sert à rien."""
    if dossier_sauvegarde.is_dir() and not (dossier_sauvegarde / 'brut').exists():
        effacer_arbre(dossier_sauvegarde, sans_erreur=True)
    projet.en_cours.unlink(missing_ok=True)


def _appliquer(projet, manifeste, libelle, cibles, depots, jeton, travail, dossier_sauvegarde):
    nouveau, ancien = travail / 'nouveau', travail / 'ancien'
    annulation = manifeste['type'] == 'avant-retour'
    quoi = f'la sauvegarde {manifeste["id"]}' if annulation else libelle
    print(f'[versions] retour à {quoi} : relecture des copies…')
    poses = []  # (copie décompressée et vérifiée, chemin final)
    for e in cibles:
        if e.get('etat') != 'present':
            continue
        if e['sorte'] == 'dossier':
            for f in e['fichiers']:
                tmp = nouveau / e['chemin'] / f['chemin']
                projet.magasin.sortir(f['objet'], f['sha256'], tmp)
                poses.append((tmp, projet.chemin(e['chemin']) / f['chemin']))
        else:
            tmp = nouveau / e['chemin']
            projet.magasin.sortir(e['objet'], e['sha256'], tmp)
            poses.append((tmp, projet.chemin(e['chemin'])))

    # 2. Sauvegarde de ce qui est en place (le retour ne perd rien)
    print('[versions] sauvegarde de ce qui est en place…')
    sauvegarde = {
        'format': FORMAT, 'type': 'avant-retour', 'nom': f'avant-retour {jeton}', 'id': jeton,
        'date': maintenant(),
        'message': (f'ce qui était en place avant l\'annulation (retour à la sauvegarde {manifeste["id"]})'
                    if annulation else f'ce qui était en place avant le retour à {libelle}'),
        'avant': projet.etat().get('en_place'),
        'depots': [dict(zip(('commit', 'branche'), position(d['depot'])), chemin=d['chemin']) for d in depots],
        'elements': projet.photographier(
            [{k: e[k] for k in ('chemin', 'sorte', 'nom') if k in e} for e in cibles], bavard=False),
    }
    ecrire_json(dossier_sauvegarde / 'version.json', sauvegarde)
    ecrire_json(projet.en_cours, {'vers': libelle, 'sauvegarde': jeton, 'debut': maintenant()})

    # 3. Le code
    remis = []
    try:
        for d, avant in zip(depots, sauvegarde['depots']):
            d['sur'] = aller_a(d['depot'], d['commit'], d['branche'])
            remis.append((d, avant))
    except Refus:
        for d, avant in remis:
            aller_a(d['depot'], avant['commit'], avant['branche'])
        _abandonner(projet, dossier_sauvegarde)
        raise

    # 4. Les fichiers en place sont d'abord mis de côté : un fichier ouvert refuse, et on défait tout
    bouges = []  # (chemin d'origine, mis de côté, est une base)
    try:
        for e in cibles:
            chemin = projet.chemin(e['chemin'])
            if e['sorte'] == 'dossier':
                existants = fichiers_de(chemin) if chemin.is_dir() else []
            else:
                existants = [Path(str(chemin) + s)
                             for s in ('',) + (COMPAGNONS_SQLITE if e['sorte'] == 'base' else ())]
            for f in existants:
                if f.is_file():
                    cote = ancien / f.relative_to(projet.racine)
                    deplacer(f, cote)
                    bouges.append((f, cote, e['sorte'] == 'base'))
    except OSError as err:
        for f, cote, _ in reversed(bouges):
            deplacer(cote, f)
        for d, avant in remis:
            aller_a(d['depot'], avant['commit'], avant['branche'])
        _abandonner(projet, dossier_sauvegarde)
        raise Refus(f'un fichier est ouvert par un autre programme ({err.filename}) : ferme-le et relance ; '
                    f'rien n\'a changé.')

    try:
        for tmp, final in poses:
            poser_fichier(tmp, final)
        # Les bases d'avant sont gardées octet pour octet avec la sauvegarde ; les autres fichiers y
        # sont déjà en copie exacte et relue, donc leur exemplaire mis de côté peut partir.
        for f, cote, base in bouges:
            if base:
                deplacer(cote, dossier_sauvegarde / 'brut' / f.relative_to(projet.racine))
        if ancien.exists():
            effacer_arbre(ancien)

        # 5. Vérification : tout doit être exactement comme dans la version
        problemes = verifier_en_place(projet, cibles, depots)
    except Exception as err:
        for f, cote, _ in bouges:  # ce qui était en place et n'a pas encore rejoint la sauvegarde
            if cote.exists():
                try:
                    deplacer(cote, dossier_sauvegarde / 'brut' / f.relative_to(projet.racine))
                except OSError:
                    pass
        projet.noter(f'retour {libelle} INTERROMPU : {err}')
        raise Refus(f'retour interrompu ({err}). Rien n\'est perdu : ce qui était en place est dans '
                    f'versions\\avant-retour\\{jeton} ; lance « versions annuler » une fois le problème réglé.')
    if problemes:
        projet.noter(f'retour {libelle} : {len(problemes)} écart(s)')
        raise Refus(f'après le retour à {libelle}, {len(problemes)} écart(s) :\n    ' + '\n    '.join(problemes)
                    + '\n  Rien n\'est perdu : « versions annuler » remet ce qui était en place.')

    projet.en_cours.unlink(missing_ok=True)
    ecrire_json(projet.etat_fichier, {'en_place': manifeste.get('avant') if annulation else libelle,
                                      'depuis': maintenant(), 'par': 'annuler' if annulation else 'retour',
                                      'sauvegarde_avant': jeton})
    ecrire_versions_md(projet)
    projet.noter(f'{"annuler" if annulation else "retour"} {libelle} (sauvegarde avant retour : {jeton})')

    code = ', '.join(f'{d["chemin"]} {d["commit"][:7]} ' + (f'(branche {d["sur"]})' if d['sur'] else '(hors branche)')
                     for d in depots)
    print(f'[versions] tout est comme à {quoi} : {code} ; {len(poses)} fichier(s), empreintes vérifiées.')
    print(f'[versions] ce qui était en place est gardé : versions\\avant-retour\\{jeton} '
          f'(« versions annuler » pour y revenir).')
    if any(not d['sur'] for d in depots):
        print('[versions] le code est hors branche : pour coder à partir d\'ici, crée d\'abord une branche '
              '(git switch -c …) ; un retour à la dernière version ramène sur la branche.')
    return 0


def verifier_en_place(projet, cibles, depots):
    problemes = []
    for d in depots:
        commit, _ = position(d['depot'])
        if commit != d['commit']:
            problemes.append(f'{d["chemin"]} : code sur {commit[:7]} au lieu de {d["commit"][:7]}')
        if modifs := changements_suivis(d['depot']):
            problemes.append(f'{d["chemin"]} : {len(modifs)} fichier(s) suivi(s) différent(s) du code enregistré')
    for e in cibles:
        chemin = projet.chemin(e['chemin'])
        if e['sorte'] == 'dossier':
            attendus = {f['chemin']: f['sha256'] for f in e.get('fichiers', [])} if e.get('etat') == 'present' else {}
            presents = {f.relative_to(chemin).as_posix(): f for f in fichiers_de(chemin)} if chemin.is_dir() else {}
            for rel in sorted(set(attendus) | set(presents)):
                if rel not in presents:
                    problemes.append(f'{e["chemin"]}/{rel} : manquant')
                elif rel not in attendus:
                    problemes.append(f'{e["chemin"]}/{rel} : en trop')
                elif empreinte(presents[rel]) != attendus[rel]:
                    problemes.append(f'{e["chemin"]}/{rel} : empreinte différente')
        elif e.get('etat') == 'present':
            if not chemin.is_file():
                problemes.append(f'{e["chemin"]} : manquant')
            elif empreinte(chemin) != e['sha256']:
                problemes.append(f'{e["chemin"]} : empreinte différente')
        elif chemin.exists():
            problemes.append(f'{e["chemin"]} : présent alors qu\'il n\'existait pas dans la version')
    return problemes


def annuler(projet):
    sauvegardes = projet.sauvegardes()
    if not sauvegardes:
        raise Refus('aucun retour à annuler')
    derniere = sauvegardes[-1]
    print(f'[versions] annulation du dernier retour : {derniere["message"]}.')
    return retour(projet, derniere)


# ─── liste, verifier, place ─────────────────────────────────────────────────

def decrire_code(manifeste):
    return ', '.join(f'{d["chemin"]} {d["commit"][:7]}' + (f' ({d["branche"]})' if d.get('branche') else '')
                     for d in manifeste['depots'])


def liste(projet):
    versions, etat = projet.versions(), projet.etat()
    if not versions:
        print('[versions] aucune version pour l\'instant (versions nouvelle -m "…").')
        return 0
    en_place = etat.get('en_place')
    for v in versions:
        marque = '  ← en place' if v['nom'] == en_place else ''
        print(f'{v["nom"]:<5} {date_lisible(v["date"])}  {decrire_code(v)}  {v["message"]}{marque}')
    if en_place:
        v = next((x for x in versions if x['nom'] == en_place), None)
        if v:
            for d in v['depots']:
                depot = projet.chemin(d['chemin'])
                if depot.exists() and position(depot)[0] != d['commit']:
                    print(f'       (le code de {d["chemin"]} a changé depuis {en_place} : nouvel enregistrement '
                          f'ou changement de branche)')
    else:
        print('       (ce qui est en place ne correspond à aucune version connue)')
    if projet.en_cours.exists():
        print('[versions] un retour a été interrompu : lance « versions annuler ».')
    s = projet.sauvegardes()
    if s:
        print(f'[versions] {len(s)} sauvegarde(s) d\'avant retour ; la dernière : {s[-1]["id"]} '
              f'({s[-1]["message"]}).')
    return 0


def verifier(projet, cible=None):
    manifestes = [charger_version(projet, cible)] if cible else projet.versions() + projet.sauvegardes()
    vus, problemes, n = {}, [], 0
    for m in manifestes:
        for objet, sha, octets in projet.objets_de(m):
            n += 1
            if objet not in vus:
                try:
                    vus[objet] = projet.magasin.lire_objet(objet)
                except (OSError, zstd.ZstdError) as e:
                    vus[objet] = (None, str(e))
            if vus[objet] != (sha, octets):
                problemes.append(f'{m["nom"]} : copie {objet[:12]}… abîmée ou manquante')
        if m['type'] == 'version':
            for d in m['depots']:
                depot = projet.chemin(d['chemin'])
                rc, commit, _ = git_rc(depot, 'rev-parse', '-q', '--verify', f'refs/tags/{m["nom"]}^{{commit}}')
                if rc or commit != d['commit']:
                    problemes.append(f'{m["nom"]} : étiquette absente ou déplacée dans {d["chemin"]}')
    print(f'[versions] {len(manifestes)} version(s) et sauvegarde(s), {n} copie(s), {len(vus)} contenu(s) '
          f'distinct(s) relu(s) : {len(problemes)} problème(s).')
    for p in problemes:
        print('  ' + p)
    return 1 if problemes else 0


def taille_dossier(d):
    return sum(f.stat().st_size for f in d.rglob('*') if f.is_file()) if d.is_dir() else 0


def place(projet):
    versions, sauvegardes = projet.versions(), projet.sauvegardes()
    tous = versions + sauvegardes
    par_objet = {}
    for m in tous:
        for objet, _, _ in projet.objets_de(m):
            par_objet.setdefault(objet, set()).add(m['nom'])
    total = projet.taille_compressee(par_objet)
    print(f'[versions] copies : {len(versions)} version(s) et {len(sauvegardes)} sauvegarde(s) d\'avant retour, '
          f'{len(par_objet)} contenu(s) distinct(s), {lisible(total)} dans {projet.dossier.name}\\objets.')
    for m in tous:
        siens = {o for o, _, _ in projet.objets_de(m)}
        seul = projet.taille_compressee({o for o in siens if par_objet[o] == {m['nom']}})
        print(f'  {m["nom"]:<26} {lisible(projet.taille_compressee(siens)):>9} au total, '
              f'{lisible(seul):>9} à elle seule')
    brut = projet.dossier / 'avant-retour'
    taille_brut = sum(taille_dossier(x / 'brut') for x in brut.iterdir()) if brut.is_dir() else 0
    print(f'  bases brutes gardées avec les sauvegardes d\'avant retour : {lisible(taille_brut)}')
    libre = shutil.disk_usage(projet.racine).free
    print(f'[versions] place libre sur le disque : {lisible(libre)}.')
    print('[versions] à trier à la main (cet outil ne supprime rien) :')
    print('  - les sauvegardes d\'avant retour anciennes et leurs bases brutes (versions\\avant-retour\\…) ;')
    print('  - « à elle seule » = ce que libérerait le retrait d\'une version (le reste est partagé) ;')
    for a in projet.reglages.get('a_trier', []):
        d = projet.chemin(a['chemin'])
        if d.exists():
            n = sum(1 for x in d.iterdir()) if d.is_dir() else 1
            print(f'  - {a["chemin"]} : {a.get("nom", "")}, {n} élément(s), {lisible(taille_dossier(d))}.')
    return 0


# ─── VERSIONS.md ────────────────────────────────────────────────────────────

def ecrire_versions_md(projet):
    versions, etat = projet.versions(), projet.etat()
    lignes = [
        '# Versions d\'Astresang',
        '',
        'Liste refaite par `outils\\versions\\versions.py` à chaque version ou retour : ne pas la modifier à la main.',
        'Une version garde tout ce qu\'il faut pour revenir en arrière : le code (étiquette Vn du dépôt), '
        'les bases (comptes, personnages, monde), le monde de départ, le mod du client et les programmes compilés.',
        '',
    ]
    en_place = etat.get('en_place')
    if en_place:
        par = {'nouvelle': 'création', 'retour': 'retour', 'annuler': 'annulation d\'un retour'}.get(etat.get('par'), '')
        lignes.append(f'**En place :** {en_place} (depuis le {date_lisible(etat["depuis"])}, {par}).')
    else:
        lignes.append('**En place :** aucune version connue.')
    lignes += [
        '',
        'Revenir à une version : `outils\\versions\\versions retour V1` · défaire ce retour : '
        '`outils\\versions\\versions annuler` · tout lister : `outils\\versions\\versions liste`.',
        '',
        '| Version | Date | Ce qui a changé | Code | Copies (compressées) |',
        '|---|---|---|---|---|',
    ]
    vus = set()
    for v in versions:
        siens = {o for o, _, _ in projet.objets_de(v)}
        neufs = siens - vus
        vus |= siens
        lignes.append(f'| {v["nom"]} | {date_lisible(v["date"])} | {v["message"].replace("|", "/")} | '
                      f'{decrire_code(v)} | {lisible(projet.taille_compressee(siens))}, dont '
                      f'{lisible(projet.taille_compressee(neufs))} de neuf |')
    s = projet.sauvegardes()
    if s:
        lignes += ['', f'Sauvegardes d\'avant retour : {len(s)} (`versions\\avant-retour\\`), la dernière : '
                       f'{s[-1]["id"]}, {s[-1]["message"]}.']
    (projet.dossier / 'VERSIONS.md').write_text('\n'.join(lignes) + '\n', encoding='utf-8')
    lisez = projet.dossier / 'LISEZ-MOI.md'
    if not lisez.exists():
        lisez.write_text(
            'Les versions V1, V2… d\'Astresang : copies compressées des bases, du mod et des programmes, '
            'tenues par outils\\versions\\versions.py (le code, lui, est dans les étiquettes du dépôt).\n\n'
            '- `VERSIONS.md` : la liste des versions (numéro, date, ce qui a changé).\n'
            '- `V1\\version.json`, `V2\\…` : ce que garde chaque version, avec les empreintes (SHA-256).\n'
            '- `objets\\` : les copies compressées (zstd), une seule fois par contenu.\n'
            '- `avant-retour\\` : ce qui était en place avant chaque retour (rien n\'est perdu).\n'
            '- `etat.json` (version en place), `journal.log` (chaque commande).\n\n'
            'Jamais sur GitHub (les bases restent en local). Mode d\'emploi : `outils\\versions\\LISEZ-MOI.md`.\n',
            encoding='utf-8')


# ─── Entrée ─────────────────────────────────────────────────────────────────

def main(argv):
    for flux in (sys.stdout, sys.stderr):
        flux.reconfigure(encoding='utf-8', errors='replace')
    p = argparse.ArgumentParser(prog='versions', description=__doc__.split('\n')[0],
                                formatter_class=argparse.RawDescriptionHelpFormatter, epilog=__doc__)
    p.add_argument('--racine', default=str(ICI.parent.parent))
    p.add_argument('--config', default=str(ICI))
    sous = p.add_subparsers(dest='commande', required=True)
    n = sous.add_parser('nouvelle')
    n.add_argument('-m', '--message', required=True)
    n.add_argument('--sauf', action='append', default=[], help="dépôt qu'une autre étape est en train de changer")
    sous.add_parser('liste')
    r = sous.add_parser('retour')
    r.add_argument('version')
    sous.add_parser('annuler')
    v = sous.add_parser('verifier')
    v.add_argument('version', nargs='?')
    sous.add_parser('place')
    args = p.parse_args(argv)
    projet = Projet(args.racine, args.config)
    try:
        if args.commande == 'nouvelle':
            return nouvelle(projet, args.message, args.sauf)
        if args.commande == 'liste':
            return liste(projet)
        if args.commande == 'retour':
            return retour(projet, charger_version(projet, args.version))
        if args.commande == 'annuler':
            return annuler(projet)
        if args.commande == 'verifier':
            return verifier(projet, args.version)
        if args.commande == 'place':
            return place(projet)
    except Refus as e:
        print(f'[versions] refusé : {e}')
        return 1
    finally:
        try:
            projet.magasin.tmp.rmdir()  # dossier de travail, seulement s'il est vide
        except OSError:
            pass
    return 2


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
