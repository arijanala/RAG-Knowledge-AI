using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

/// <summary>Where the original PDF bytes are kept so citations can link to a viewable source.</summary>
public sealed class DocumentStoreOptions
{
    public const string SectionName = "DocumentStore";

    /// <summary>Relative paths are resolved against the ASP.NET Core content root.</summary>
    [Required, MinLength(1)]
    public string RootPath { get; set; } = Path.Combine("App_Data", "documents");

    /// <summary>Set false when you only want metadata/vector search and no source links.</summary>
    public bool Enabled { get; set; } = true;
}
