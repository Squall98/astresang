using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Astresang.Tests.Identite;

// Contrat des patchs avec les assemblies générées du client, inspectées sans les charger.
public sealed class MetadonneesClientTests
{
    [Fact]
    public void Le_client_fige_expose_le_formateur_du_chat()
    {
        AvecMetadonnees("Il2CppCore.dll", lecteur =>
        {
            var chatMessage = Type(lecteur, "Il2CppCore.Chat.Messages", "ChatMessage");
            var formateur = lecteur.GetTypeDefinition(Type(lecteur, "Il2Cpp", "hau"));
            var cibles = new List<string>();
            foreach (var handle in formateur.GetMethods())
            {
                var methode = lecteur.GetMethodDefinition(handle);
                var signature = lecteur.GetBlobReader(methode.Signature);
                var entete = signature.ReadSignatureHeader();
                if (entete.IsInstance || entete.IsGeneric) continue;
                int parametres = signature.ReadCompressedInteger();
                if (parametres is not (1 or 2) || signature.ReadSignatureTypeCode() != SignatureTypeCode.String
                    || signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle || signature.ReadTypeHandle() != chatMessage)
                    continue;
                if (parametres == 1 || signature.ReadSignatureTypeCode() == SignatureTypeCode.String)
                    cibles.Add(lecteur.GetString(methode.Name));
            }

            Assert.Contains("bnfx", cibles);
            Assert.Contains("bngi", cibles);
        });
    }

    [Fact]
    public void Le_client_fige_expose_les_textes_localises_et_les_textes_d_information()
    {
        AvecMetadonnees("Il2CppCore.Localization.dll", lecteur =>
        {
            var type = Type(lecteur, "Il2CppCore.Localization", "LocalizedStringUtilities");
            var typesDeCle = new List<SignatureTypeCode>();
            foreach (var handle in lecteur.GetTypeDefinition(type).GetMethods())
            {
                var methode = lecteur.GetMethodDefinition(handle);
                if (lecteur.GetString(methode.Name) != "GetLocalized") continue;
                var signature = lecteur.GetBlobReader(methode.Signature);
                Assert.False(signature.ReadSignatureHeader().IsInstance);
                Assert.True(signature.ReadCompressedInteger() > 0);
                Assert.Equal(SignatureTypeCode.String, signature.ReadSignatureTypeCode());
                typesDeCle.Add(signature.ReadSignatureTypeCode());
            }

            Assert.Equal(3, typesDeCle.Count(x => x == SignatureTypeCode.Int32));
            Assert.Equal(1, typesDeCle.Count(x => x == SignatureTypeCode.UInt32));
            Assert.Equal(3, typesDeCle.Count(x => x == SignatureTypeCode.String));
        });

        AvecMetadonnees("Il2CppAnkama.Dofus.Core.DataCenter.dll", lecteur =>
        {
            var type = Type(lecteur, "Il2CppCore.DataCenter.Metadata.Communication", "InfoMessageData");
            var proprietes = lecteur.GetTypeDefinition(type).GetProperties()
                .Select(h => lecteur.GetString(lecteur.GetPropertyDefinition(h).Name)).ToArray();
            Assert.Contains("text", proprietes);
            Assert.Contains("textId", proprietes);
        });
    }

    private static TypeDefinitionHandle Type(MetadataReader lecteur, string espace, string nom)
        => Assert.Single(lecteur.TypeDefinitions, h =>
        {
            var type = lecteur.GetTypeDefinition(h);
            return lecteur.GetString(type.Namespace) == espace && lecteur.GetString(type.Name) == nom;
        });

    private static void AvecMetadonnees(string fichier, Action<MetadataReader> verifier)
    {
        string? client = Environment.GetEnvironmentVariable("DOFUS_CLIENT_DIR");
        if (string.IsNullOrWhiteSpace(client)) return;
        string chemin = Path.Combine(client, "MelonLoader", "Il2CppAssemblies", fichier);
        using var flux = File.OpenRead(chemin);
        using var pe = new PEReader(flux);
        verifier(pe.GetMetadataReader());
    }
}
