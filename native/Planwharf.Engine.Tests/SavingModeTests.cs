// Tests for SavingMode.cs. Cases are named after engine/saving-mode.test.cjs.
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class SavingModeTests
{
    [Fact(DisplayName = "three modes, and an unknown value is Normal")]
    public void Three_modes_and_an_unknown_value_is_Normal()
    {
        Assert.Equal(new[] { "normal", "safe", "ultra-safe" }, SavingMode.Modes);
        Assert.Equal("normal", SavingMode.Default);
        Assert.Equal("normal", SavingMode.Normalize(" Normal "));
        Assert.Equal("safe", SavingMode.Normalize("SAFE"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra safe"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra_safe"));
        Assert.Null(SavingMode.Normalize("nope"));
        Assert.Equal("normal", SavingMode.Persisted(null));
        Assert.Equal("normal", SavingMode.Persisted("nope"));
        Assert.Equal("safe", SavingMode.Persisted("sicura"));
        Assert.Equal("ultra-safe", SavingMode.Persisted("ultra sicura"));
    }

    [Fact(DisplayName = "class follows leadTier, and a Team weight wins")]
    public void Class_follows_leadTier_and_a_Team_weight_wins()
    {
        var flagship = new JsonObject { ["id"] = "fable", ["weight"] = "premium", ["leadTier"] = 0, ["weightSource"] = "lineup" };
        var mid = new JsonObject { ["id"] = "sonnet", ["weight"] = "default", ["leadTier"] = 1, ["weightSource"] = "lineup" };
        var light = new JsonObject { ["id"] = "haiku", ["weight"] = "light", ["leadTier"] = 2, ["weightSource"] = "lineup" };
        Assert.Equal("flagship", SavingMode.ModelClass(flagship));
        Assert.Equal("mid", SavingMode.ModelClass(mid));
        Assert.Equal("light", SavingMode.ModelClass(light));
        // Effort in the name does not change class: the caller passes the leadTier rank.
        var flashHigh = new JsonObject
        {
            ["id"] = "flash",
            ["label"] = "Gemini 3.8 Flash (High)",
            ["weight"] = "light",
            ["leadTier"] = 2,
            ["weightSource"] = "lineup"
        };
        Assert.Equal("light", SavingMode.ModelClass(flashHigh, 2));
        var overridden = new JsonObject { ["id"] = "fable", ["weight"] = "light", ["leadTier"] = 0, ["weightSource"] = "team" };
        Assert.Equal("light", SavingMode.ModelClass(overridden, 0));
        Assert.Equal("premium", SavingMode.TeamWeight("premium"));
        Assert.Equal("premium", SavingMode.TeamWeight("flagship"));
        Assert.Equal("default", SavingMode.TeamWeight("mid"));
        Assert.Null(SavingMode.TeamWeight("nope"));
    }

    [Fact(DisplayName = "Safe drops flagships and Ultra safe keeps light models only")]
    public void Safe_drops_flagships_and_Ultra_safe_keeps_light_models_only()
    {
        var flagship = new JsonObject { ["leadTier"] = 0, ["weight"] = "premium", ["weightSource"] = "lineup" };
        var mid = new JsonObject { ["leadTier"] = 1, ["weight"] = "default", ["weightSource"] = "lineup" };
        var light = new JsonObject { ["leadTier"] = 2, ["weight"] = "light", ["weightSource"] = "lineup" };
        Assert.True(SavingMode.Allows("normal", flagship));
        Assert.True(SavingMode.Allows("normal", mid));
        Assert.True(SavingMode.Allows("normal", light));
        Assert.False(SavingMode.Allows("safe", flagship));
        Assert.True(SavingMode.Allows("safe", mid));
        Assert.True(SavingMode.Allows("safe", light));
        Assert.False(SavingMode.Allows("ultra-safe", flagship));
        Assert.False(SavingMode.Allows("ultra-safe", mid));
        Assert.True(SavingMode.Allows("ultra-safe", light));
        Assert.Equal(new[] { "mid", "light" }, SavingMode.AllowedClasses("safe"));
        Assert.Equal(new[] { "light" }, SavingMode.AllowedClasses("ultra-safe"));
    }

    [Fact(DisplayName = "chat orders name the three modes in English and Italian")]
    public void Chat_orders_name_the_three_modes_in_English_and_Italian()
    {
        AssertOrder("mode normal", "normal");
        AssertOrder("modalità normale", "normal");
        AssertOrder("mode safe", "safe");
        AssertOrder("modalità sicura", "safe");
        AssertOrder("mode ultra safe", "ultra-safe");
        AssertOrder("modalità ultra sicura", "ultra-safe");
        Assert.Null(SavingMode.Order("mode talk"));
        Assert.Null(SavingMode.Order("mode plan"));
    }

    [Fact(DisplayName = "labels and stop reasons name the mode")]
    public void Labels_and_stop_reasons_name_the_mode()
    {
        Assert.Equal("Safe", SavingMode.Label("safe", "en"));
        Assert.Equal("Sicura", SavingMode.Label("safe", "it"));
        Assert.Equal("Ultra sicura", SavingMode.Label("ultra-safe", "it"));
        Assert.Equal("Normal", SavingMode.Label("normal", "en"));
        var reason = SavingMode.BlockedReason(new JsonObject
        {
            ["mode"] = "safe",
            ["title"] = "Fix the list",
            ["role"] = "Build",
            ["leftOut"] = new JsonArray("Fable"),
            ["underLimit"] = new JsonArray("Haiku")
        });
        Assert.Contains("Stopped: Safe allows no model for Build", reason);
        Assert.Contains("leaves out Fable", reason);
        Assert.Contains("under their limit: Haiku", reason);
        Assert.Contains("keeps Haiku", SavingMode.LeadFallbackNote("ultra-safe", new JsonObject { ["label"] = "Haiku" }));
        Assert.Contains("light model to verify", SavingMode.VerifyLightNote("ultra-safe"));
        Assert.Contains("mid and light", SavingMode.LeadInstruction("safe"));
        Assert.Equal("", SavingMode.LeadInstruction("normal"));
        Assert.Equal(
            "Stopped: Safe allows no model for Build on \"Fix the list\". Safe leaves out Fable. under their limit: Haiku. Change the saving mode in Team, or give an allowed model the role.",
            reason);
        Assert.Equal(
            "Ultra safe allows no lead. Planwharf keeps Haiku, the best model of the lowest class that can still answer.",
            SavingMode.LeadFallbackNote("ultra-safe", new JsonObject { ["label"] = "Haiku" }));
        Assert.Equal(
            "Safe allows no lead. Planwharf keeps sonnet, the best model of the lowest class that can still answer.",
            SavingMode.LeadFallbackNote("safe", new JsonObject { ["label"] = "", ["id"] = "sonnet" }));
        Assert.Equal(
            "Ultra safe uses a light model to verify. The usual strong model for Verify gives way to this mode.",
            SavingMode.VerifyLightNote("ultra-safe"));
        Assert.Equal(
            "Saving mode is Safe: do not choose a flagship model for the lead or the crew. Use mid and light models only.",
            SavingMode.LeadInstruction("safe"));
        Assert.Equal(
            "Saving mode is Ultra safe: use light models only for the lead and the crew. A light model verifies, and that replaces the usual strong model for Verify.",
            SavingMode.LeadInstruction("ultra-safe"));
        Assert.Equal("Saving mode is now Safe. It applies from the next step.", SavingMode.ChangedSentence("safe", "en"));
        Assert.Equal("La modalità di risparmio è ora Ultra sicura. Vale dal prossimo passo.", SavingMode.ChangedSentence("ultra-safe", "it"));
        Assert.Equal("La modalità di risparmio è ora Normale. Vale dal prossimo passo.", SavingMode.ChangedSentence("normal", "it"));
        Assert.Equal("Saving mode is now Safe. It applies from the next step.", SavingMode.ChangedSentence("safe", "IT"));
        Assert.Equal(
            "Stopped: Ultra safe allows no model for Verify on \"" + new string('A', 80) + "\". Change the saving mode in Team, or give an allowed model the role.",
            SavingMode.BlockedReason(new JsonObject
            {
                ["mode"] = "ultra-safe",
                ["title"] = new string('A', 80) + "YZ",
                ["role"] = "Verify"
            }));
        var emoji = new string('a', 79) + "\U0001F600";
        Assert.Equal(81, emoji.Length);
        Assert.Equal(
            "Stopped: Safe allows no model for Build on \"" + emoji.Substring(0, 80) + "\". Change the saving mode in Team, or give an allowed model the role.",
            SavingMode.BlockedReason(new JsonObject { ["mode"] = "safe", ["title"] = emoji }));
        Assert.Equal(
            "Stopped: Safe allows no model for Build on this step. Safe leaves out A, B. Change the saving mode in Team, or give an allowed model the role.",
            SavingMode.BlockedReason(new JsonObject
            {
                ["mode"] = "safe",
                ["title"] = "",
                ["leftOut"] = new JsonArray("A", "B")
            }));
        Assert.Equal(
            "Stopped: Normal allows no model for Build on this step. Change the saving mode in Team, or give an allowed model the role.",
            SavingMode.BlockedReason(new JsonObject()));
        var omitted = Assert.Throws<InvalidOperationException>(() => SavingMode.BlockedReason(null));
        Assert.Equal(
            "Cannot destructure property 'mode' of '(intermediate value)(intermediate value)(intermediate value)' as it is null.",
            omitted.Message);
        var leftOutNull = new JsonObject();
        leftOutNull["leftOut"] = null;
        var leftOut = Assert.Throws<InvalidOperationException>(() => SavingMode.BlockedReason(leftOutNull));
        Assert.Equal("Cannot read properties of null (reading 'length')", leftOut.Message);
        var underLimitNull = new JsonObject();
        underLimitNull["underLimit"] = null;
        var underLimit = Assert.Throws<InvalidOperationException>(() => SavingMode.BlockedReason(underLimitNull));
        Assert.Equal("Cannot read properties of null (reading 'length')", underLimit.Message);
    }

    [Fact(DisplayName = "chat orders survive punctuation, odd spaces, and a missing accent")]
    public void Chat_orders_survive_punctuation_odd_spaces_and_a_missing_accent()
    {
        AssertOrder("  Mode Safe. ", "safe");
        AssertOrder("mode ultra  safe!", "ultra-safe");
        AssertOrder("modalita sicura", "safe");
        AssertOrder("modalità ultra sicura.", "ultra-safe");
        Assert.Null(SavingMode.Order("mode safe please"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra__safe"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("  ULTRA   SAFE  "));
        Assert.Equal("normal", SavingMode.Persisted(""));
        AssertOrder("mode safe?", "safe");
        AssertOrder("MODE ULTRA-SAFE!!!", "ultra-safe");
        AssertOrder("MODALITÀ NORMALE", "normal");
        AssertOrder("MODALITA SICURA", "safe");
        AssertOrder("  modalita   normale.  ", "normal");
        Assert.Null(SavingMode.Order(""));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra\tsafe"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra\n safe"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra\u00a0safe"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra___safe"));
        Assert.Equal("safe", SavingMode.Normalize("sicuro"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultra sicuro"));
        Assert.Equal("ultra-safe", SavingMode.Normalize("ultrasafe"));
        // A hyphenated Italian form is not one of the accepted phrases.
        Assert.Null(SavingMode.Normalize("Ultra_Sicura"));
        // U+0085 is white space in .NET and is not white space in JavaScript.
        Assert.Null(SavingMode.Normalize("\u0085ultra safe\u0085"));
    }

    [Fact(DisplayName = "class uses an integer tier, and only the JavaScript weight keys")]
    public void Class_uses_an_integer_tier_and_only_the_JavaScript_weight_keys()
    {
        Assert.Equal(new[] { "premium", "default", "light" }, SavingMode.WeightClass.Keys.ToArray());
        Assert.Equal("flagship", SavingMode.WeightClass["premium"]);
        Assert.Equal("mid", SavingMode.WeightClass["default"]);
        Assert.Equal("light", SavingMode.WeightClass["light"]);
        Assert.Equal("Normal", SavingMode.Labels["en"]["normal"]);
        Assert.Equal("Safe", SavingMode.Labels["en"]["safe"]);
        Assert.Equal("Ultra safe", SavingMode.Labels["en"]["ultra-safe"]);
        Assert.Equal("Normale", SavingMode.Labels["it"]["normal"]);
        Assert.Equal("Sicura", SavingMode.Labels["it"]["safe"]);
        Assert.Equal("Ultra sicura", SavingMode.Labels["it"]["ultra-safe"]);

        var teamFlagship = JsonNode.Parse("{\"weightSource\":\"team\",\"weight\":\"flagship\"}")!.AsObject();
        Assert.Equal("mid", SavingMode.ModelClass(teamFlagship));
        Assert.Equal("mid", ModelRouting.ModelClass(teamFlagship));
        var teamFlagshipTier = JsonNode.Parse("{\"weightSource\":\"team\",\"weight\":\"flagship\",\"leadTier\":0}")!.AsObject();
        Assert.Equal("flagship", SavingMode.ModelClass(teamFlagshipTier));
        var fraction = JsonNode.Parse("{\"leadTier\":1.5,\"weight\":\"premium\"}")!.AsObject();
        Assert.Equal("flagship", SavingMode.ModelClass(fraction));
        var whole = JsonNode.Parse("{\"leadTier\":1.0,\"weight\":\"premium\"}")!.AsObject();
        Assert.Equal("mid", SavingMode.ModelClass(whole));
        Assert.Equal("mid", SavingMode.ModelClass(new JsonObject { ["weight"] = "Premium" }));
        Assert.Equal("mid", SavingMode.ModelClass(new JsonObject { ["weight"] = " light " }));
        Assert.Equal("flagship", SavingMode.ModelClass(new JsonObject { ["weightSource"] = "team", ["weight"] = "Light", ["leadTier"] = 0 }));
        Assert.Equal("mid", SavingMode.ModelClass(null));
        Assert.Equal("light", SavingMode.ModelClass(null, 2));
        Assert.Equal("flagship", SavingMode.ModelClass(new JsonObject { ["leadTier"] = 5, ["weight"] = "premium" }));
        Assert.Equal("light", SavingMode.ModelClass(new JsonObject { ["leadTier"] = "1", ["weight"] = "light" }));
        Assert.Equal("mid", SavingMode.ModelClass(new JsonObject { ["weightSource"] = "team", ["weight"] = "default" }, 0));
        Assert.Equal(new[] { "flagship", "mid", "light" }, SavingMode.AllowedClasses("normal"));
        Assert.Equal(new[] { "flagship", "mid", "light" }, SavingMode.AllowedClasses("nope"));
        Assert.Equal("premium", SavingMode.TeamWeight(" Flagship "));
        Assert.Equal("default", SavingMode.TeamWeight("DEFAULT"));
        Assert.Equal("light", SavingMode.TeamWeight(" light "));
        Assert.Null(SavingMode.TeamWeight(""));
        Assert.Equal("ultra-safe", ModelRouting.PersistedSavingMode("ultra__safe"));
        Assert.Equal("ultra-safe", ModelRouting.PersistedSavingMode("ultra   safe"));
        Assert.Equal("Safe", ModelRouting.SavingModeLabel("sicura"));
        Assert.False(ModelRouting.AllowsSavingMode("ultra-safe", new JsonObject { ["leadTier"] = 0, ["weight"] = "premium" }));
        Assert.Equal(
            "Claude Opus is flagship, and Ultra safe does not allow it.",
            ModelRouting.SavingModeError(new JsonObject { ["label"] = "", ["id"] = "Claude Opus", ["weightSource"] = "team", ["weight"] = "premium" }, "ultra-safe"));
    }

    private static void AssertOrder(string text, string mode)
    {
        var order = SavingMode.Order(text);
        Assert.NotNull(order);
        Assert.Equal(new[] { "action", "savingMode" }, order.Select(pair => pair.Key).ToArray());
        Assert.Equal("saving-mode", order["action"]!.GetValue<string>());
        Assert.Equal(mode, order["savingMode"]!.GetValue<string>());
    }
}
