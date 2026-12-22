using System;
using System.Collections.Generic;
using System.Linq;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.App;

public class FormSchemaTests
{
    private static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static IEnumerable<FormCard> AllCards() => FormSchema.Basic.Concat(FormSchema.Advanced);

    [Fact]
    public void BasicAndAdvanced_AreNotEmpty_AndUseCorrectTabs()
    {
        Assert.NotEmpty(FormSchema.Basic);
        Assert.NotEmpty(FormSchema.Advanced);
        Assert.All(FormSchema.Basic, card => Assert.Equal("basic", card.Tab));
        Assert.All(FormSchema.Advanced, card => Assert.Equal("advanced", card.Tab));
    }

    [Fact]
    public void Schema_CoversEveryEditableNetworkConfigProperty()
    {
        var fieldKeys = AllCards()
            .SelectMany(card => card.Fields)
            .Select(field => field.Key)
            .ToList();

        var expected = typeof(NetworkConfig)
            .GetProperties()
            .Select(p => p.Name)
            .Where(name => !string.Equals(name, nameof(NetworkConfig.InstanceName), StringComparison.Ordinal))
            .Select(ToCamelCase)
            .ToList();

        Assert.NotEmpty(expected);
        foreach (var propertyKey in expected)
        {
            Assert.Contains(propertyKey, fieldKeys);
        }

        var unexpected = fieldKeys
            .Where(key => !expected.Contains(key, StringComparer.Ordinal))
            .ToList();
        Assert.Empty(unexpected);
    }

    [Fact]
    public void Schema_HasNoDuplicateFieldKeys()
    {
        var fieldKeys = AllCards()
            .SelectMany(card => card.Fields)
            .Select(field => field.Key)
            .ToList();
        Assert.Equal(fieldKeys.Count, fieldKeys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void DisplayName_Dhcp_AndWhitelist_FieldsArePresent()
    {
        var fields = AllCards().SelectMany(c => c.Fields).ToList();
        Assert.Contains(fields, f => f.Key == "displayName");
        Assert.Contains(fields, f => f.Key == "dhcp" && f.Type == FormFieldType.Switch);
        Assert.Contains(fields, f => f.Key == "enableForeignNetworkWhitelist" && f.Type == FormFieldType.Switch);
        Assert.Contains(fields, f => f.Key == "foreignNetworkWhitelist" && f.Type == FormFieldType.StringList);
    }

    [Fact]
    public void MtuField_IsNumber_WithRange576To1500()
    {
        var mtu = Assert.Single(AllCards().SelectMany(c => c.Fields), f => f.Key == "mtu");
        Assert.Equal(FormFieldType.Number, mtu.Type);
        Assert.Equal(576d, mtu.From);
        Assert.Equal(1500d, mtu.To);
    }

    [Fact]
    public void SelectFields_HaveOptions()
    {
        var selects = AllCards().SelectMany(c => c.Fields).Where(f => f.Type == FormFieldType.Select).ToList();
        Assert.NotEmpty(selects);
        Assert.All(selects, field =>
        {
            Assert.NotNull(field.Options);
            Assert.NotEmpty(field.Options!);
        });

        var encryptionAlgorithm = Assert.Single(selects, f => f.Key == "encryptionAlgorithm");
        Assert.Contains("aes-gcm", encryptionAlgorithm.Options!);
        var defaultProtocol = Assert.Single(selects, f => f.Key == "defaultProtocol");
        Assert.Contains("tcp", defaultProtocol.Options!);
        Assert.Contains("udp", defaultProtocol.Options!);
        Assert.Contains("ws", defaultProtocol.Options!);
        Assert.Contains("wss", defaultProtocol.Options!);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    [InlineData("en")]
    public void EveryCardAndFieldTitleKey_ResolvesInEveryLanguage(string language)
    {
        foreach (var card in AllCards())
        {
            Assert.False(string.IsNullOrWhiteSpace(card.TitleKey));
            var cardTitle = Localization.T(card.TitleKey, language);
            Assert.NotEqual(card.TitleKey, cardTitle);

            foreach (var field in card.Fields)
            {
                Assert.False(string.IsNullOrWhiteSpace(field.Key));
                Assert.False(string.IsNullOrWhiteSpace(field.TitleKey));
                var fieldTitle = Localization.T(field.TitleKey, language);
                Assert.NotEqual(field.TitleKey, fieldTitle);
            }
        }
    }
}
