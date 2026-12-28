using System;

namespace FightClip;

public class ClipItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceVideoId { get; set; }
    public string SourcePath { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string Title { get; set; } = "";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public string ComboRecipe { get; set; } = "";
    public string StartCondition { get; set; } = "";
    public string Damage { get; set; } = "";
    public string Notes { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string OpponentName { get; set; } = "";
    public string MatchResult { get; set; } = "";
    public DateTime? MatchDate { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
