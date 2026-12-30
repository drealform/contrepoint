using WonderBuild.Presentation.Services.Audio;

namespace WonderBuild.Presentation.Tests;

public sealed class SpokenNamesTests
{
    [Theory]
    [InlineData("I changed flow.py.", "I changed flow dot P-Y.")]
    [InlineData("settings.json, main.go", "settings dot json, main dot go")]
    [InlineData("Narrator.SpeakAsync() in src/Audio/Narrator.cs", "Narrator dot SpeakAsync() in src/Audio/Narrator dot C-S")]
    [InlineData("all .cs files, .gitignore and (.editorconfig)", "all dot C-S files, dot gitignore and ( dot editorconfig)")]
    [InlineData("Task.Run(Read).Result", "Task dot Run(Read) dot Result")]
    [InlineData("app.1.2.min.js", "app.1.2 dot min dot J-S")]
    public void ADotInAName_IsSaid(string written, string spoken) => Assert.Equal(spoken, SpokenNames.InEnglish(written));

    [Theory]
    [InlineData("It works. The next step waits... then goes on.")]
    [InlineData("Version 1.1.2 on net10.0 is 3.5 times faster, by .5 seconds.")]
    [InlineData("Some names, e.g. this one, i.e. in the U.S. only.")]
    [InlineData("")]
    public void OtherDots_Stay(string text) => Assert.Equal(text, SpokenNames.InEnglish(text));
}
