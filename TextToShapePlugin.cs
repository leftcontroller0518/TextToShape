using System;
using System.Reflection;
using System.Windows;
using HarmonyLib;
using YukkuriMovieMaker.Plugin;

namespace TextToShape;

/// <summary>
/// タイムライン上のテキストアイテムを右クリックメニューから図形アイテム「線」に変換する YMM4 プラグイン。
/// </summary>
[PluginDetails(AuthorName = "TextToShape")]
public sealed class TextToShapePlugin : IPlugin
{
    private const string HarmonyId = "com.ymm4.plugin.texttoshape";
    private static bool _initialized;

    public string Name => "TextToShape";

    public PluginDetailsAttribute Details =>
        (PluginDetailsAttribute)Attribute.GetCustomAttribute(GetType(), typeof(PluginDetailsAttribute))!;

    public TextToShapePlugin()
    {
        InitializeOnce();
    }

    private static void InitializeOnce()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;

        try
        {
            var harmony = new Harmony(HarmonyId);
            harmony.PatchAll(Assembly.GetExecutingAssembly());
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"TextToShape プラグインの初期化に失敗しました:\n{ex.Message}\n\n{ex.StackTrace}",
                "TextToShape Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
