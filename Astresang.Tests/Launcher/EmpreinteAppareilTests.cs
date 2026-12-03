using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Launcher.Appareil;
using Astresang.Launcher.Reseau;
using Astresang.Server.Comptes.Appareils;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>Une source de matériel fixe (un faux PC).</summary>
    internal sealed class SourceFixe(MaterielLu m) : ISourceMateriel
    {
        public MaterielLu M { get; set; } = m;
        public MaterielLu Lire() => M;
    }

    /// <summary>
    /// L'empreinte du PC côté launcher (étape DL-09) : quatre éléments en empreinte, code d'appareil stable malgré une
    /// pièce changée, machine virtuelle repérée sans prendre un vrai PC (Hyper-V allumé, disque virtuel monté) pour une VM.
    /// </summary>
    public sealed class EmpreinteAppareilTests
    {
        private static readonly ReglagesAppareil R = ReglagesAppareil.Charger(Path.GetTempPath());

        /// <summary>Un portable de joueur ordinaire (valeurs inventées, de la forme de celles d'un vrai PC).</summary>
        internal static MaterielLu Portable(string suffixe = "") => new()
        {
            Systeme = "win",
            SystemeFabricant = "LENOVO", SystemeModele = "82RG", SystemeSerie = "PF3ABCD" + suffixe,
            SystemeUuid = "4c4c4544-0042-3510-8051-b4c04f4d3" + (suffixe.Length > 0 ? "999" : "132"),
            BiosFabricant = "LENOVO", BiosVersion = "HACN44WW",
            CarteMereFabricant = "LENOVO", CarteMereModele = "LNVNB161216", CarteMereSerie = "MB123456789" + suffixe,
            ProcesseurNom = "AMD Ryzen 7 6800H with Radeon Graphics", ProcesseurId = "178BFBFF00A40F41", ProcesseurCoeurs = 16,
            DisqueModele = "WDC PC SN740 SDDPNQD-1T00", DisqueSerie = "E823_8FA6_BF53_0001_001B_448B_4A1B_2C3D" + suffixe,
            Installation = "8f3c2a10-1b2c-4d5e-9f00-112233445566" + suffixe,
        };

        private static EmpreinteAppareil E(MaterielLu m) => new(new SourceFixe(m), R);

        [Fact]
        public void Le_format_est_celui_que_le_serveur_lit()
        {
            var r = E(Portable()).Calculer()!;
            Assert.StartsWith("m1.", r.Appareil);
            var lue = EmpreinteMaterielle.Lire(r.Appareil);
            Assert.NotNull(lue);
            Assert.Equal(r.Code, lue!.Code);
            Assert.Equal("win", lue.Systeme);
            Assert.False(lue.MachineVirtuelle);
            Assert.Equal(4, lue.Connus);
            Assert.Equal(EmpreinteAppareil.NomsElements, EmpreinteMaterielle.Noms);
            Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", r.Code);
        }

        [Fact]
        public void Aucun_numero_de_serie_ne_part_en_clair()
        {
            var m = Portable();
            string a = E(m).Calculer()!.Appareil;
            foreach (string clair in new[] { m.CarteMereSerie, m.DisqueSerie, m.Installation, m.SystemeUuid, m.ProcesseurNom, m.SystemeSerie })
                Assert.DoesNotContain(clair, a, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Trois_lectures_du_meme_PC_donnent_le_meme_appareil_et_le_meme_code()
        {
            var magasin = new PreferencesEnMemoire();
            var codes = Enumerable.Range(0, 3).Select(_ => E(Portable()).Calculer(magasin)!).ToList();
            Assert.Single(codes.Select(c => c.Appareil).Distinct());
            Assert.Single(codes.Select(c => c.Code).Distinct());
        }

        [Fact]
        public void Une_piece_changee_garde_le_code_deux_pieces_le_changent()
        {
            var magasin = new PreferencesEnMemoire();
            var source = new SourceFixe(Portable());
            var e = new EmpreinteAppareil(source, R);
            string code = e.Calculer(magasin)!.Code;

            source.M = Portable() with { DisqueSerie = "NOUVEAU-DISQUE-42" };
            var apres = e.Calculer(magasin)!;
            Assert.Equal(code, apres.Code);
            Assert.NotEqual(EmpreinteMaterielle.Lire(apres.Appareil)!.Elements[2], "");

            // Puis Windows réinstallé sur le nouveau disque : 3 sur 4 encore par rapport à la dernière fois → même code.
            source.M = source.M with { Installation = "11111111-2222-3333-4444-555555555555" };
            Assert.Equal(code, e.Calculer(magasin)!.Code);

            // Carte mère et processeur changés d'un coup (un autre PC) : 2 sur 4 seulement → nouveau code.
            source.M = source.M with { CarteMereSerie = "AUTRE", SystemeUuid = "", SystemeSerie = "", ProcesseurNom = "Intel Core i9", ProcesseurId = "BFEBFBFF000B0671" };
            Assert.NotEqual(code, e.Calculer(magasin)!.Code);
        }

        [Fact]
        public void Le_seuil_local_se_regle_dans_le_fichier()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "dl09-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            try
            {
                File.WriteAllText(Path.Combine(dossier, "appareil.json"), "{ \"seuilLocal\": 4 }");
                var r4 = ReglagesAppareil.Charger(dossier);
                Assert.Equal(4, r4.SeuilLocal);
                Assert.NotEmpty(r4.ReglesVm); // les autres clés gardent la valeur embarquée
                var magasin = new PreferencesEnMemoire();
                var source = new SourceFixe(Portable());
                var e = new EmpreinteAppareil(source, r4);
                string code = e.Calculer(magasin)!.Code;
                source.M = Portable() with { DisqueSerie = "NOUVEAU-DISQUE-42" };
                Assert.NotEqual(code, e.Calculer(magasin)!.Code);
            }
            finally { Directory.Delete(dossier, true); }
        }

        [Fact]
        public void Le_code_revient_le_meme_sans_les_preferences()
        {
            Assert.Equal(E(Portable()).Calculer(new PreferencesEnMemoire())!.Code, E(Portable()).Calculer(new PreferencesEnMemoire())!.Code);
        }

        [Fact]
        public void Les_valeurs_d_usine_ne_comptent_pas()
        {
            var m = Portable() with { CarteMereSerie = "Default string", SystemeUuid = "03000200-0400-0500-0006-000700080009", SystemeSerie = "To be filled by O.E.M." };
            var r = E(m).Calculer()!;
            Assert.Equal("", r.Elements[0]);
            Assert.Equal(3, EmpreinteMaterielle.Lire(r.Appareil)!.Connus);

            var rien = new MaterielLu { Systeme = "win", CarteMereSerie = "None", DisqueSerie = "0000000000000000" };
            Assert.Null(E(rien).Calculer());
        }

        // ─── Machines virtuelles ────────────────────────────────────────────────────────────

        public static IEnumerable<object[]> Vms() => new[]
        {
            new object[] { "vmware", Portable() with { SystemeFabricant = "VMware, Inc.", SystemeModele = "VMware20,1" } },
            new object[] { "virtualbox", Portable() with { SystemeFabricant = "innotek GmbH", SystemeModele = "VirtualBox", DisqueModele = "VBOX HARDDISK" } },
            new object[] { "hyper-v", Portable() with { SystemeFabricant = "Microsoft Corporation", SystemeModele = "Virtual Machine", BiosFabricant = "Microsoft Corporation" } },
            new object[] { "qemu", Portable() with { SystemeFabricant = "QEMU", SystemeModele = "Standard PC (Q35 + ICH9, 2009)" } },
            new object[] { "kvm", Portable() with { SystemeFabricant = "Red Hat", SystemeModele = "KVM" } },
            new object[] { "xen", Portable() with { SystemeFabricant = "Xen", SystemeModele = "HVM domU" } },
            new object[] { "parallels", Portable() with { SystemeFabricant = "Parallels Software International Inc.", SystemeModele = "Parallels Virtual Platform" } },
        };

        [Theory]
        [MemberData(nameof(Vms))]
        public void Une_machine_virtuelle_est_reperee(string indice, MaterielLu m)
        {
            var r = E(m).Calculer()!;
            Assert.True(r.MachineVirtuelle);
            Assert.Equal(indice, r.IndiceVm);
            var lue = EmpreinteMaterielle.Lire(r.Appareil)!;
            Assert.True(lue.MachineVirtuelle);
            Assert.Equal(indice, lue.IndiceVm);
        }

        [Fact]
        public void Un_vrai_PC_n_est_pas_pris_pour_une_machine_virtuelle()
        {
            // Un portable de joueur, un PC Microsoft (Surface) et un disque système ordinaire : jamais une VM.
            Assert.False(E(Portable()).Calculer()!.MachineVirtuelle);
            Assert.False(E(Portable() with { SystemeFabricant = "Microsoft Corporation", SystemeModele = "Surface Laptop 5" }).Calculer()!.MachineVirtuelle);
            // Un disque virtuel monté (VHD, lecteur de développement) n'est pas une raison : seule une règle du fichier compte.
            Assert.False(E(Portable() with { DisqueModele = "Msft Virtual Disk" }).Calculer()!.MachineVirtuelle);
        }

        [Fact]
        public void Le_vrai_PC_de_ce_poste_est_lu_stable_et_n_est_pas_une_machine_virtuelle()
        {
            if (!OperatingSystem.IsWindows()) return;
            var lus = Enumerable.Range(0, 3).Select(_ => new EmpreinteAppareil(new SourceMaterielWindows(), R).Calculer(new PreferencesEnMemoire())).ToList();
            Assert.All(lus, l => Assert.NotNull(l));
            Assert.Single(lus.Select(l => l!.Appareil).Distinct());
            Assert.False(lus[0]!.MachineVirtuelle, "Ce PC est pris pour une machine virtuelle : " + lus[0]!.IndiceVm);
            Assert.True(EmpreinteMaterielle.Lire(lus[0]!.Appareil)!.Connus >= 3, "Moins de 3 éléments lisibles sur ce PC");
        }

        // ─── Lecture de la table SMBIOS ─────────────────────────────────────────────────────

        [Fact]
        public void La_table_SMBIOS_se_lit()
        {
            var t = new List<byte>();
            void Structure(byte type, byte[] formate, params string[] chaines)
            {
                t.Add(type); t.Add((byte)(4 + formate.Length)); t.Add(0); t.Add(0);
                t.AddRange(formate);
                if (chaines.Length == 0) { t.Add(0); t.Add(0); return; }
                foreach (var c in chaines) { t.AddRange(Encoding.ASCII.GetBytes(c)); t.Add(0); }
                t.Add(0);
            }
            Structure(0, new byte[] { 1, 2, 0, 0 }, "LENOVO", "HACN44WW");
            var sys = new byte[0x19 - 4];
            sys[0] = 1; sys[1] = 2; sys[2] = 0; sys[3] = 3;
            for (int i = 0; i < 16; i++) sys[4 + i] = (byte)(i + 1);
            Structure(1, sys, "LENOVO", "82RG", "PF3ABCD");
            Structure(2, new byte[] { 1, 2, 0, 3 }, "LENOVO", "LNVNB161216", "MB123");
            var cpu = new byte[0x10 - 4];
            for (int i = 0; i < 8; i++) cpu[4 + i] = (byte)(0xA0 + i);
            Structure(4, cpu);
            Structure(127, Array.Empty<byte>());
            var brut = new byte[8 + t.Count];
            BitConverter.GetBytes((uint)t.Count).CopyTo(brut, 4);
            t.CopyTo(brut, 8);

            var d = SourceMaterielWindows.AnalyserSmbios(brut);
            Assert.Equal("LENOVO", d["biosFabricant"]);
            Assert.Equal("HACN44WW", d["biosVersion"]);
            Assert.Equal("82RG", d["systemeModele"]);
            Assert.Equal("PF3ABCD", d["systemeSerie"]);
            Assert.Equal(new Guid(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray()).ToString("D"), d["systemeUuid"]);
            Assert.Equal("MB123", d["carteMereSerie"]);
            Assert.Equal("A0A1A2A3A4A5A6A7", d["processeurId"]);
            Assert.Empty(SourceMaterielWindows.AnalyserSmbios(new byte[3]));
        }

        [Fact]
        public void Linux_se_lit_dans_sys_et_etc()
        {
            string racine = Path.Combine(Path.GetTempPath(), "dl09-linux-" + Guid.NewGuid().ToString("N"));
            try
            {
                string dmi = Path.Combine(racine, "sys", "class", "dmi", "id");
                Directory.CreateDirectory(dmi);
                Directory.CreateDirectory(Path.Combine(racine, "proc"));
                Directory.CreateDirectory(Path.Combine(racine, "etc"));
                File.WriteAllText(Path.Combine(dmi, "sys_vendor"), "QEMU\n");
                File.WriteAllText(Path.Combine(dmi, "product_name"), "Standard PC\n");
                File.WriteAllText(Path.Combine(racine, "proc", "cpuinfo"), "processor\t: 0\nmodel name\t: AMD EPYC 7B13\n");
                File.WriteAllText(Path.Combine(racine, "etc", "machine-id"), "0123456789abcdef0123456789abcdef\n");
                var m = new SourceMaterielLinux(racine).Lire();
                Assert.Equal("lin", m.Systeme);
                Assert.Equal("AMD EPYC 7B13", m.ProcesseurNom);
                Assert.Equal("0123456789abcdef0123456789abcdef", m.Installation);
                var r = E(m).Calculer()!;
                Assert.True(r.MachineVirtuelle);
                Assert.Equal("lin", EmpreinteMaterielle.Lire(r.Appareil)!.Systeme);
            }
            finally { if (Directory.Exists(racine)) Directory.Delete(racine, true); }
        }

        // ─── La session du launcher ─────────────────────────────────────────────────────────

        [Fact]
        public void La_session_envoie_l_empreinte_du_materiel_et_garde_le_hasard_en_repli()
        {
            var magasin = new PreferencesEnMemoire();
            var s = new SessionLanceur(magasin, E(Portable()));
            Assert.StartsWith("m1.", s.Appareil);
            Assert.Equal(s.Appareil, s.Appareil);
            Assert.Matches("^.{4}-.{4}-.{4}$", s.CodeAppareil);
            Assert.Equal(s.CodeAppareil, magasin.Lire(EmpreinteAppareil.CleCode));

            var sansMateriel = new SessionLanceur(new PreferencesEnMemoire(), new EmpreinteAppareil(new SourceMaterielVide("mac"), R));
            Assert.DoesNotContain(".", sansMateriel.Appareil);
            Assert.True(sansMateriel.Appareil.Length >= 16);
            Assert.Equal("", sansMateriel.CodeAppareil);
        }
    }
}
