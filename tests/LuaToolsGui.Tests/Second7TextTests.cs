using System.Globalization;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second7TextTests
{
    [Fact]
    public void TheDateAGameWasAddedIsWrittenInTheChosenLanguage()
    {
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("de");
            var tile = new LuaTileViewModel(42, "", new DateTime(2026, 6, 5), "TestGame", false);

            Assert.StartsWith("Hinzugefügt ", tile.AddedLabel);
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before; }
    }
}
