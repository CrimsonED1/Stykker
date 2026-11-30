using Stykker.Pairing;
using Stykker.Shared.Config;

namespace Stykker.Shared.Tests;

// Die festen Ports der Suite (AGENTS.md, Ports and files): ein Wert ändert sich nur mit Absicht, hier steht er fest.
public class StykkerPortsTests
{
    [Fact]
    public void The_fixed_ports_are_the_hub_llm_and_sys_block()
    {
        Assert.Equal(17400, StykkerPorts.Hub);
        Assert.Equal(17401, StykkerPorts.Llm);
        Assert.Equal(17402, StykkerPorts.Sys);
    }

    [Fact]
    public void Over_https_every_tool_sits_40_ports_higher()
    {
        Assert.Equal(17440, StykkerPorts.OverHttps(StykkerPorts.Hub));
        Assert.Equal(StykkerPorts.MeshShareHttps, StykkerPorts.OverHttps(StykkerPorts.MeshShare));
        Assert.Equal(17441, StykkerPorts.ForScheme("https", StykkerPorts.Llm));
        Assert.Equal(17401, StykkerPorts.ForScheme("http", StykkerPorts.Llm));
        Assert.Equal("'self' https://pc:17440", Stykker.Shared.Web.FrameAncestors.Policy("https", "pc:17441", StykkerPorts.Hub));
    }

    [Fact]
    public void The_default_hub_list_uses_the_fixed_ports()
    {
        var defaults = HubModules.Defaults.ToDictionary(m => m.Id, m => m.Port);

        Assert.Equal(StykkerPorts.Sys, defaults["sys"]);
        Assert.Equal(StykkerPorts.Llm, defaults["llm"]);
    }
}
