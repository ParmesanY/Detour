namespace ServiceLib.Tests.Common;

public class CustomConfigObservatoryTests
{
    private const string Profile = """
        {
          "outbounds":[
            {"tag":"node-1","protocol":"vless"},
            {"tag":"node-2","protocol":"vless"},
            {"tag":"spare","protocol":"vless"}
          ],
          "routing":{
            "balancers":[{"tag":"pool","selector":["node-"],"strategy":{"type":"leastPing"},"fallbackTag":"spare"}],
            "rules":[{"network":"tcp,udp","balancerTag":"pool"}]
          },
          "burstObservatory":{"subjectSelector":["node"],"pingConfig":{
            "timeout":"3s","interval":"2m","sampling":1,"destination":"https://www.gstatic.com/generate_204"}}
        }
        """;

    [Test]
    [Arguments("leastPing")]
    [Arguments("leastLoad")]
    public async Task GeneratedCopyChangesOnlyProbeTiming(string strategy)
    {
        var input = Profile.Replace("leastPing", strategy);
        var output = CustomConfigFragment.ApplyPolicy(input, null, null);
        var expected = JsonNode.Parse(input.Replace("3s", "6s").Replace("2m", "1m"));
        await Assert.That(JsonNode.DeepEquals(JsonNode.Parse(output), expected)).IsTrue();
        await Assert.That(ReferenceEquals(output, CustomConfigFragment.ApplyPolicy(output, null, null))).IsTrue();

        var test = JsonNode.Parse(CustomConfigFragment.BuildTestConfig(input, 23456, null)!)!;
        await Assert.That(JsonNode.DeepEquals(test["burstObservatory"], expected!["burstObservatory"])).IsTrue();
    }

    [Test]
    [Arguments("node-2", "other")]
    [Arguments("node-2", "node-1")]
    [Arguments("[\"node\"]", "[\"node-1\"]")]
    [Arguments("[\"node-\"]", "[\"spare\"]")]
    [Arguments("leastPing", "random")]
    [Arguments("leastPing", "roundRobin")]
    [Arguments("3s", "10s")]
    [Arguments("3s", "1s")]
    [Arguments("2m", "20s")]
    [Arguments("\"sampling\":1", "\"sampling\":1,\"httpMethod\":\"GET\"")]
    [Arguments("\"sampling\":1", "\"sampling\":1,\"connectivity\":\"https://example.test/\"")]
    [Arguments("\"sampling\":1", "\"sampling\":3")]
    [Arguments("\"sampling\":1", "\"sampling\":null")]
    [Arguments("www.gstatic.com", "example.test")]
    [Arguments("burstObservatory", "observatory")]
    public async Task PreservesUnrelatedPolicies(string before, string after)
    {
        var json = Profile.Replace(before, after);
        await Assert.That(ReferenceEquals(json, CustomConfigFragment.ApplyPolicy(json, null, null))).IsTrue();
    }
}
