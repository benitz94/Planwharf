using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static class PhoneSetupView
{
    public static string Status(string state, string language) => Strings.T(state switch
    {
        "wrong_token" => "Wrong bot token. Copy the token from @BotFather and save again.",
        "conflict" => "Telegram Conflict: another app, computer or webhook is using this bot. Stop the other listener and try again.",
        "no_message" => "No message yet. Send this code to your bot, then check again.",
        "connected" => "Telegram is connected.",
        "disabled" => "Turn Telegram on, then save and check the connection.",
        "missing_token" => "Paste the bot token, then save and check the connection.",
        "not_checked" => "Save and check the connection to see whether Telegram is ready.",
        _ => "Could not reach Telegram. Check your connection and try again."
    }, language);
}
