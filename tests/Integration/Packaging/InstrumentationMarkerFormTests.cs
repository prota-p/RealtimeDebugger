using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RealtimeDebugger.Observation.Infrastructure;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// Which `.rtd/instrument.props` the package imports. Importing runs what is in the file, and the file may come from any folder above the project, so the form must leave nothing that can run.
/// </summary>
/// <remarks>The pattern is taken out of the targets of the package and matched here without a build. That MSBuild applies it is tested in <see cref="InstrumentationPackageSeparationE2ETests"/>.</remarks>
[Trait("Category", "Integration")]
public sealed class InstrumentationMarkerFormTests
{
    private static readonly Regex Form = ReadForm();

    [Fact]
    public void Form_ShouldAcceptWhatTheDebuggerWrites()
    {
        Assert.Matches(Form, InstrumentationMarkerFile.Content);
        Assert.Matches(Form, InstrumentationMarkerFile.Content.ReplaceLineEndings("\r\n"));
        Assert.Matches(Form, InstrumentationMarkerFile.Content.Replace("true</RtdbAuto>", "false</RtdbAuto>", StringComparison.Ordinal));
    }

    /// <summary>Editors may save the file with a byte order mark. The targets read it with File.ReadAllText, which removes it.</summary>
    [Fact]
    public void Form_ShouldAcceptAByteOrderMark()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, InstrumentationMarkerFile.Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Assert.Matches(Form, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><RtdbAuto>true</RtdbAuto></PropertyGroup></Project>")]
    [InlineData("<!-- a --><Project><!-- <b --><PropertyGroup><!----></PropertyGroup><!-- c --></Project><!-- d -->\n")]
    [InlineData("<Project><PropertyGroup><RtdbOnly>\r\n  App;\r\n  Lib > 1\r\n</RtdbOnly></PropertyGroup></Project>")]
    // Things that run
    [InlineData("<Project><PropertyGroup></PropertyGroup><Target Name=\"X\" /></Project>", false)]
    [InlineData("<Project><Import Project=\"evil.targets\" /><PropertyGroup></PropertyGroup></Project>", false)]
    [InlineData("<Project Sdk=\"Evil\"><PropertyGroup></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup></PropertyGroup><PropertyGroup></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup Condition=\"true\"></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbAuto Condition=\"true\">true</RtdbAuto></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><OutputPath>x</OutputPath></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbAuto>true</RtdbOnly></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbOnly>$([System.IO.File]::ReadAllText('x'))</RtdbOnly></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbOnly>&#36;([System.IO.File]::ReadAllText('x'))</RtdbOnly></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbOnly>@(Compile)</RtdbOnly></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbOnly>%24(x)</RtdbOnly></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><RtdbOnly><![CDATA[$(x)]]></RtdbOnly></PropertyGroup></Project>", false)]
    // Comments whose end could be read in two ways, and a declaration that could name another encoding
    [InlineData("<Project><PropertyGroup><!-- a --><Evil /><!-- b --></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><!-- a -- b --></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><!-- a ---></PropertyGroup></Project>", false)]
    [InlineData("<Project><PropertyGroup><!-- a > b --></PropertyGroup></Project>", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-7\"?><Project><PropertyGroup></PropertyGroup></Project>", false)]
    [InlineData("<!DOCTYPE Project [<!ENTITY x SYSTEM \"x\">]><Project><PropertyGroup></PropertyGroup></Project>", false)]
    [InlineData("", false)]
    public void Form_ShouldAcceptOnlyPlainValuesAndComments(string marker, bool accepted = true)
        => Assert.Equal(accepted, Form.IsMatch(marker));

    private static Regex ReadForm()
    {
        var targets = XDocument.Load(Path.Combine(PackageUserRepository.RepositoryRoot(), "src", "Instrumentation", "build", "RealtimeDebugger.Instrumentation.decide.targets"));
        string Property(string name) => targets.Descendants(name).Single().Value;

        var call = Property("_RtdbMarkerAccepted");
        var start = call.IndexOf('\'', StringComparison.Ordinal) + 1;
        return new Regex(call[start..call.LastIndexOf('\'')]
            .Replace("$(_RtdbMarkerGap)", Property("_RtdbMarkerGap"), StringComparison.Ordinal)
            .Replace("$(_RtdbMarkerValue)", Property("_RtdbMarkerValue"), StringComparison.Ordinal));
    }
}
