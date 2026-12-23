using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Shared;

namespace Scada.Hmi.Tests;

public sealed class EnergyWorkbookTests
{
    [Fact]
    public void ExportKeepsNumbersAndLeavesMissingEnergyBlank()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "report.xlsx");
            EnergyWorkbook.Write(path, "摘要 <測試>", [
                new("2026-12-23 00:00", 1666.667, 1666.667, 60, 3600), new("2026-12-23 01:00", null, null, 0, 3600)]);
            using var zip = ZipFile.OpenRead(path);
            using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var rows = XElement.Load(stream).Descendants().Where(e => e.Name.LocalName == "row").ToArray();
            Assert.Equal("摘要 <測試>", rows[0].Value);
            string[] Cells(int row) => rows[row].Elements().Select(c => c.Value).ToArray();
            Assert.Equal("1666.667", Cells(3)[1]);
            Assert.Equal("60", Cells(3)[3]);
            Assert.Equal("", Cells(4)[1]); // 缺測留白，不能寫成 0
        }
        finally { folder.Delete(true); }
    }
}
