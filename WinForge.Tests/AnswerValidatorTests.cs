using System.Xml.Linq;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class AnswerValidatorTests
{
    private static readonly XNamespace U = "urn:schemas-microsoft-com:unattend";
    private const string Secret = "Teste<XML>&\"áç'";
    private static SetupOptions Full() => new()
    {
        ComputerName = "LAB-01", UserName = "Operador", Password = Secret, AutoLogon = true,
        AcceptEula = true, HidePrivacy = true, HideNetwork = true, HideOnlineAccount = true,
        Language = "pt-BR", Locale = "pt-BR", Keyboard = "pt-BR", TimeZone = "UTC",
        BypassNRO = true, BypassCPUCheck = true, BypassRAMCheck = true, BypassTPMCheck = true,
        BypassSecureBootCheck = true, Partition = true, DiskNumber = "2", ConfirmErase = "APAGAR 2"
    };

    [Fact]
    public void SerializedAnswerRequiresEveryFieldInItsOwnPassAndNoUnrequestedValues()
    {
        var plan = Full();
        var original = XElement.Parse(Provision.Xml(plan, "x64", true, preview: false), LoadOptions.PreserveWhitespace);
        Provision.ValidateAnswer(original, "amd64", plan, true, false);

        // A mesma resposta deve ser rejeitada se faltar qualquer campo, se uma lista
        // repetir item, se o valor mudar ou se um atributo extra desviar a semântica.
        var all = original.DescendantsAndSelf().ToArray();
        for (int i = 0; i < all.Length; i++)
        {
            void Reject(Action<XElement> mutate)
            {
                var copy = new XElement(original);
                mutate(copy.DescendantsAndSelf().ElementAt(i));
                var error = Assert.Throws<InvalidDataException>(() =>
                    Provision.ValidateAnswer(copy, "9", plan, true, false));
                Assert.DoesNotContain(Secret, error.ToString());
                Assert.DoesNotContain("Operador", error.ToString());
            }

            if (i > 0)
            {
                Reject(node => node.Remove());
                Reject(node => node.AddAfterSelf(new XElement(node)));
            }
            Reject(node => node.SetAttributeValue("extra", Secret));
            if (!all[i].HasElements) Reject(node => node.Value += "alterado");
            foreach (var attribute in all[i].Attributes().Where(a => !a.IsNamespaceDeclaration))
                Reject(node => node.SetAttributeValue(attribute.Name, Secret));
        }
    }

    [Fact]
    public void PreviewOnlyAcceptsMaskedSecretsAndItsOwnQueueDiskAndArchitecture()
    {
        var options = Full();
        options.ConfirmErase = "";
        options.Language = "pt-"; // Edição ainda em curso.
        var draft = Provision.BuildAnswer(options, "x64", true, true);
        Assert.DoesNotContain(Secret, draft.ToString());
        Assert.Empty(draft.Descendants(U + "ImageInstall"));
        Assert.Single(draft.DescendantNodes().OfType<XComment>());
        Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(draft, "x86", options, true, true));
        Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(draft, "amd64", options, false, true));
        Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(draft, "x64", options, true, false));
        var values = draft.Descendants(U + "Password").Elements(U + "Value").ToArray();
        Assert.Equal(2, values.Length);
        foreach (var value in values)
        {
            value.Value = Secret;
            var error = Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(draft, "x64", options, true, true));
            Assert.DoesNotContain(Secret, error.ToString());
            value.Value = "••••••";
        }
        draft.DescendantNodes().OfType<XComment>().Single().Value = Secret;
        Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(draft, "x64", options, true, true));
    }

    [Fact]
    public void CorrectStringsCannotHideWrongOrderExtraInstructionsOrEmbeddedMarkup()
    {
        var plan = Full();
        var original = Provision.BuildAnswer(plan, "x64", true, false);
        void Reject(Action<XElement> mutate)
        {
            var root = new XElement(original);
            mutate(root);
            Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(root, "x64", plan, true, false));
        }

        Reject(root => root.ReplaceNodes(root.Elements().Reverse().ToArray()));
        Reject(root => root.Descendants(U + "FirstLogonCommands").Single().ReplaceNodes(
            root.Descendants(U + "SynchronousCommand").Reverse().ToArray()));
        Reject(root => root.Descendants(U + "Order").First().ReplaceNodes(new XElement(U + "Value", "1")));
        Reject(root => root.Descendants(U + "Order").First().ReplaceNodes(new XCData("1")));
        Reject(root => root.Add(new XProcessingInstruction("unexpected", Secret)));
        Reject(root => root.Descendants(U + "Path").First().Name = XNamespace.None + "Path");
        Reject(root => root.Descendants(U + "component").First().SetAttributeValue("processorArchitecture", "x64"));
        Reject(root => root.Descendants(U + "Password").First().Add(new XComment(Secret)));
        plan.AutoLogon = false;
        Assert.Throws<InvalidDataException>(() => Provision.ValidateAnswer(original, "x64", plan, true, false));
    }
}
