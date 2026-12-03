"""Le protocole de Dofus 3 tel que le parle Astresang, juste ce qu'il faut au bot.

Une trame = longueur (varint) + message protobuf. Trois enveloppes (voir
Astresang/Astresang.Server/Network/ConnectionProtocol.cs) :
  f1 { f1 { f1: "type.ankama.com/xyz", f2: contenu } }            poussé par le serveur
  f2 { f1 { f1: "type.ankama.com/xyz", f2: contenu }, f2: -1 }    envoyé par le client
  f3 { f1 { ... }, f2: id de la demande }                           réponse du serveur
La phase de connexion (choix du serveur) parle sans enveloppe (GameProtocol.proto).
"""
import asyncio

PREFIXE = b"type.ankama.com/"


# ─── varints ─────────────────────────────────────────────────────────────────────────

def varint(n):
    if n < 0:
        n += 1 << 64
    out = bytearray()
    while True:
        b = n & 0x7F
        n >>= 7
        if n:
            out.append(b | 0x80)
        else:
            out.append(b)
            return bytes(out)


def lire_varint(buf, pos):
    n = shift = 0
    while True:
        if pos >= len(buf):
            raise ValueError("varint coupé")
        b = buf[pos]
        pos += 1
        n |= (b & 0x7F) << shift
        if not b & 0x80:
            return n, pos
        shift += 7
        if shift > 63:
            raise ValueError("varint trop long")


def signe(n):
    return n - (1 << 64) if n >= 1 << 63 else n


# ─── lecture et écriture de messages ─────────────────────────────────────────────────

def champs(buf):
    """Liste de (numéro, type, valeur) : int pour un varint, bytes pour un bloc."""
    out, pos = [], 0
    while pos < len(buf):
        tag, pos = lire_varint(buf, pos)
        num, typ = tag >> 3, tag & 7
        if typ == 0:
            v, pos = lire_varint(buf, pos)
        elif typ == 2:
            n, pos = lire_varint(buf, pos)
            v, pos = bytes(buf[pos:pos + n]), pos + n
        elif typ == 1:
            v, pos = bytes(buf[pos:pos + 8]), pos + 8
        elif typ == 5:
            v, pos = bytes(buf[pos:pos + 4]), pos + 4
        else:
            raise ValueError(f"type de champ {typ}")
        out.append((num, typ, v))
    return out


def premier(buf, num, typ=None, defaut=None):
    for n, t, v in champs(buf):
        if n == num and (typ is None or t == typ):
            return v
    return defaut


def tous(buf, num, typ=None):
    return [v for n, t, v in champs(buf) if n == num and (typ is None or t == typ)]


def empaquetes(buf):
    vals, pos = [], 0
    while pos < len(buf):
        v, pos = lire_varint(buf, pos)
        vals.append(v)
    return vals


class Pb:
    def __init__(self):
        self.b = bytearray()

    def var(self, num, v):
        self.b += varint(num << 3) + varint(v)
        return self

    def octets(self, num, v):
        if isinstance(v, str):
            v = v.encode("utf-8")
        self.b += varint(num << 3 | 2) + varint(len(v)) + v
        return self

    def msg(self, num, pb):
        return self.octets(num, bytes(pb.b if isinstance(pb, Pb) else pb))

    def paquet(self, num, valeurs):
        return self.octets(num, b"".join(varint(x) for x in valeurs))

    def fin(self):
        return bytes(self.b)


# ─── enveloppes ──────────────────────────────────────────────────────────────────────

def _any(op, contenu):
    a = Pb().octets(1, PREFIXE + op.encode())
    if contenu:
        a.octets(2, contenu)
    return a


def du_client(op, contenu=b""):
    """Un message comme le client l'envoie : racine f2, id de demande -1."""
    return Pb().msg(2, Pb().msg(1, _any(op, contenu)).var(2, -1)).fin()


def du_serveur(op, contenu=b""):
    return Pb().msg(1, Pb().msg(1, _any(op, contenu))).fin()


def ouvrir(trame):
    """(racine, opcode, contenu) d'une trame enveloppée, ou (racine, None, None)."""
    try:
        for num, typ, v in champs(trame):
            if typ != 2 or num not in (1, 2, 3):
                continue
            a = premier(v, 1, 2)
            if a is None:
                continue
            url = premier(a, 1, 2)
            if url and url.startswith(PREFIXE):
                return num, url[len(PREFIXE):].decode("ascii", "replace"), premier(a, 2, 2, b"")
    except ValueError:
        pass
    return None, None, None


# ─── trames sur le réseau ────────────────────────────────────────────────────────────

async def lire_trame(reader):
    n = shift = 0
    while True:
        b = await reader.readexactly(1)
        n |= (b[0] & 0x7F) << shift
        if not b[0] & 0x80:
            break
        shift += 7
        if shift > 28:
            raise ValueError("longueur de trame invalide")
    if n > 8 * 1024 * 1024:
        raise ValueError("trame trop grosse")
    return await reader.readexactly(n)


def trame(contenu):
    return varint(len(contenu)) + contenu
