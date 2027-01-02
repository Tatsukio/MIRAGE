namespace MIRAGE.Shared.Cfg;

/// <summary>The Settings.cfg entries the tools read or write.</summary>
public static class GameSettings
{
    /// <summary>Game language, e.g. 'uk', 'de'.</summary>
    public const string Language = "Root/Global/Language";

    /// <summary>
    /// '0': the server runs the .usl scripts from the Data folders (needed by MIRAGE). '1': it runs the compiled
    /// scripts (the original game).
    /// </summary>
    public const string UseUslCpp = "Root/Pest/Server/UseUslCPP";

    public const string AutoKillCache = "Root/Global/AutoKillCache";

    /// <summary>
    /// '1': players may command their allies' units (MIRAGE option). PWServer reads it once, when it starts (the server
    /// object's constructor, PWServer 0x450991); a missing entry counts as '0'.
    /// </summary>
    public const string AllowAlienCommands = "Root/Server/AllowAlienCommands";

    /// <summary>MIRAGE default of <see cref="AllowAlienCommands"/> (on since the settings revision v3).</summary>
    public const string AllowAlienCommandsDefault = "1";

    /// <summary>Loads the file, sets one value and saves the file if the value changed.</summary>
    public static bool SetValue(string p_CfgFile, string p_Path, string p_Value)
    {
        var document = CfgDocument.Load(p_CfgFile);
        if (!document.Set(p_Path, p_Value))
        {
            return false;
        }
        document.Save();
        return true;
    }
}