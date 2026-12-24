using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Pages.Customers;

namespace Bastion.Tests;

public class CustomerTests
{
    [Fact]
    public void Tags_AreTrimmedDedupedAndLimited()
    {
        var tags = DetailsModel.ParseTags(" Wartungsvertrag, wartungsvertrag ;VIP\n\n" + string.Join(",", Enumerable.Range(0, 50).Select(i => "t" + i)));
        Assert.Equal("Wartungsvertrag", tags[0]);
        Assert.Equal("VIP", tags[1]);
        Assert.Equal(30, tags.Length);
        Assert.All(tags, t => Assert.True(t.Length <= 40));
    }

    [Fact]
    public void CompanyData_RoundTripsAndCleans()
    {
        var data = new CompanyData { LegalName = "  Beispiel GmbH\u0007 ", VatId = "DE123456789", Managers = new string('x', 900) }.Clean();
        Assert.Equal("Beispiel GmbH", data.LegalName);
        Assert.Equal(500, data.Managers.Length);
        var back = CompanyData.Parse(data.ToJson());
        Assert.Equal(data, back);
        Assert.Equal(new CompanyData(), CompanyData.Parse("{kaputt"));
    }

    [Fact]
    public void CompanyData_KeepsReportTextsAndValidColorOnly()
    {
        var data = new CompanyData { BrandColor = " #14B8A6 ", Heading1 = "Vorwort", Text1 = "**Hallo**\n\n- Punkt" }.Clean();
        Assert.Equal("#14b8a6", data.BrandColor);
        Assert.Equal("**Hallo**\n\n- Punkt", data.Text1);
        Assert.Equal(data, CompanyData.Parse(data.ToJson()));
        Assert.Equal("", new CompanyData { BrandColor = "red;}" }.Clean().BrandColor);
    }

    [Theory]
    [InlineData("portal.example.com/a", "https://portal.example.com/a")]
    [InlineData("http://192.0.2.1:8080/", "http://192.0.2.1:8080/")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("javascript://example.com/%0aalert(1)", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("", null)]
    public void Links_AllowOnlyWebAddresses(string input, string? expected) => Assert.Equal(expected, Bastion.Server.Customers.WebLinks.NormalizeUrl(input));

    [Fact]
    public void Logo_TypeComesFromContent()
    {
        Assert.Equal("image/png", DetailsModel.ImageType([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]));
        Assert.Equal("image/webp", DetailsModel.ImageType("RIFF0000WEBPVP8 "u8));
        Assert.Null(DetailsModel.ImageType("<svg xmlns='http://www.w3.org/2000/svg'/>"u8));
        Assert.Null(DetailsModel.ImageType([]));
    }

    [Fact]
    public void UpdateSelection_GroupsByDeviceAndRejectsBadInput()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var map = DetailsModel.ParseUpdateSelection($"{a}|u1\n{a}|u2\n{b}|u1\n{a}|u1")!;
        Assert.Equal(["u1", "u2"], map[a]);
        Assert.Equal(["u1"], map[b]);
        // Leer hieße beim Agent „alle installieren“, das darf hier nie passieren.
        Assert.Null(DetailsModel.ParseUpdateSelection(""));
        Assert.Null(DetailsModel.ParseUpdateSelection($"{a}|"));
        Assert.Null(DetailsModel.ParseUpdateSelection($"{a}|u1,u2"));
    }

    [Fact]
    public void Assignment_MatchesCustomerNumberAndTags()
    {
        var d = new DeviceFacts(Guid.NewGuid(), "PC-01", ["Workstation"], "Windows 11 Pro", null, null, null, [], Guid.NewGuid(), "Kunde", null, null, [], [],
            CustomerNumber: "K-1001", CustomerTags: ["VIP", "Wartungsvertrag"]);
        bool M(string field, string cmp, string value)
        {
            var rule = new RuleDefinition(Guid.NewGuid(), "r", true, new HashSet<Guid>(), new HashSet<Guid>(),
                new FilterNode { Op = "and", Items = [new FilterNode { Field = field, Cmp = cmp, Value = value }] });
            return new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = rule }).Matches(rule, d);
        }
        Assert.True(M("customerNumber", "eq", "K-1001"));
        Assert.False(M("customerNumber", "eq", "K-1002"));
        Assert.True(M("customerTags", "contains", "vip"));
        Assert.False(M("customerTags", "contains", "Gold"));
        Assert.NotNull(AssignmentFilter.Find("customerTags"));
    }
}
