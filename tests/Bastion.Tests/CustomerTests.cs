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
    public void Assignment_MatchesCustomerNumberAndTags()
    {
        var d = new DeviceFacts(Guid.NewGuid(), "PC-01", "Workstation", "Windows 11 Pro", null, null, null, [], Guid.NewGuid(), "Kunde", null, null, [], [],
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
