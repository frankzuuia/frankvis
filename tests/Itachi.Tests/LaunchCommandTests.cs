using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Voice;
using Xunit;

namespace Itachi.Tests;

public class LaunchCommandTests
{
    [Theory]
    [InlineData("Jarvis. Abre Google Studio.")]
    [InlineData("Abre una ventana nueva de Google Studio.")]
    [InlineData("Abre una pestaña con Google Estudio en Brave")]
    [InlineData("En el Brave que está abierto, abre una nueva pestaña con Google AI Studio.")]
    [InlineData("Abre Google IA Studio en Brave")]
    public void GoogleStudioInBrave(string words)
    {
        var intent = Router.Read(words);
        Assert.Equal("url.open", intent?.Name);
        Assert.Equal("https://aistudio.google.com/", intent?["site"]);
        Assert.Equal("brave", intent?["browser"]);
    }

    [Theory]
    [InlineData("Abre Ruhavik.", "Ruhavik")]
    [InlineData("Jarvis, abre la aplicación de Ruhavik.", "Ruhavik")]
    [InlineData("Ábreme la app WA Business, por favor.", "WA Business")]
    [InlineData("Jarvis, en mi escritorio hay una aplicación que se llama Ruhavik, ábrela.", "Ruhavik")]
    [InlineData("Abre el acceso directo de Gemini", "Gemini")]
    public void Launch(string phrase, string name)
    {
        var intent = Router.Read(phrase);
        Assert.Equal("app.open", intent?.Name);
        Assert.Equal(name, intent?["app"]);
    }

    [Theory]
    [InlineData("Jarvis. Tú, mute.")]
    [InlineData("Vale, güey. Jarvis, mute.")]
    [InlineData("Mute")]
    [InlineData("Jarvis, deja de escucharme.")]
    [InlineData("Ponte en mute")]
    [InlineData("Pausa la escucha.")]
    public void PauseOnly(string phrase)
    {
        Assert.True(Conversation.IsMute(phrase));
        Assert.False(Conversation.VolumeRequested(phrase));
    }

    [Theory]
    [InlineData("Silencia la PC")]
    [InlineData("Mute el volumen")]
    [InlineData("sube el volumen")]
    public void WindowsAudio(string phrase)
    {
        Assert.False(Conversation.IsMute(phrase));
        Assert.True(Conversation.VolumeRequested(phrase));
    }

    [Fact] public void DesktopLinksKeepTheirLaunchArguments()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-shortcuts-");
        try
        {
            var path = Path.Combine(dir.FullName, "Ruhavik - BlueStacks App Player 1.lnk");
            File.WriteAllText(path, "");
            File.WriteAllText(Path.Combine(dir.FullName, "Desinstalar Ruhavik.lnk"), "");
            Assert.Equal(("Ruhavik", path), Assert.Single(HandsService.Shortcuts(dir.FullName)));
        }
        finally { dir.Delete(true); }
    }
}
