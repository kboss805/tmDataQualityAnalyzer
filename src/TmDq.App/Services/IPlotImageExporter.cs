using System.Threading.Tasks;
using TmDq.App.Models.Export;

namespace TmDq.App.Services;

/// <summary>Writes the plot as an image file.</summary>
public interface IPlotImageExporter
{
    /// <summary>The file the image goes to and its format, and whether it was written (with the reason when
    /// not).</summary>
    Task<(string Path, ImageFormat Format, WriteResult Written)> ExportAsync(string path);
}