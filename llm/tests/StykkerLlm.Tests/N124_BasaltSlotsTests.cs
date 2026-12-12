using System.Text.Json;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Basalt meldet /slots mit eigenen Feldnamen (tok_s, generated, prefill_done, reused, started) statt llama.cpp's
// next_token/id_task. Ohne Übersetzung zeigte Stykker bei einem Basalt-Server keine tok/s.
[TestClass]
public class N124_BasaltSlotsTests
{
    private static JsonElement Slot(string json) => JsonDocument.Parse(json).RootElement;

    [TestMethod]
    public void DecodingSlot_GivesServerTpsAndPromptWithoutReusedTokens()
    {
        var s = BasaltSlot.TryRead(Slot("""
            {"id":0,"n_ctx":204800,"is_processing":true,"state":"decoding","tok_s":192.2,"generated":53,"max_tokens":32768,
             "prompt_tokens":54916,"prefill_done":54916,"reused":54856,"ctx_used":54969,"started":1797094645.5371375}
            """));
        Assert.IsNotNull(s);
        Assert.AreEqual(192.2, s.Tps, 1e-9);
        Assert.AreEqual(53, s.Generated);
        Assert.AreEqual(54969, s.CtxUsed);
        Assert.AreEqual(60, s.PromptDone, "gelesen = prefill_done minus wiederverwendet");
        Assert.AreEqual(54856, s.PromptCached);
        Assert.AreEqual(32768, s.MaxTokens);
        Assert.AreEqual(1797094645537L, s.Task, "eine Anfrage = ihr Startzeitpunkt");
    }

    [TestMethod]
    public void PrefillSlot_WithoutReusedOrDone_StillReads()
    {
        var s = BasaltSlot.TryRead(Slot("""
            {"id":0,"is_processing":true,"state":"prefill","tok_s":0.0,"generated":0,"max_tokens":32768,"prompt_tokens":56748,
             "prefill_done":null,"reused":null,"ctx_used":56748,"started":1797094653.0077622}
            """));
        Assert.IsNotNull(s);
        Assert.AreEqual(0, s.Generated);
        Assert.AreEqual(0, s.PromptDone);
        Assert.AreEqual(-1, s.PromptCached);
    }

    [TestMethod]
    public void IdleSlot_HasNoTask_AndLlamaSlotIsNotBasalt()
    {
        var idle = BasaltSlot.TryRead(Slot("""
            {"id":0,"is_processing":false,"state":"idle","tok_s":0.0,"generated":0,"max_tokens":null,"prompt_tokens":0,
             "prefill_done":0,"reused":null,"ctx_used":54856,"started":null}
            """));
        Assert.IsNotNull(idle);
        Assert.AreEqual(-1L, idle.Task);
        Assert.IsNull(BasaltSlot.TryRead(Slot("""
            {"id":0,"id_task":7,"is_processing":true,"n_ctx":8192,"next_token":[{"n_decoded":12,"n_remain":100}]}
            """)), "llama.cpp bleibt beim bisherigen Weg");
    }
}
