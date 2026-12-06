namespace Beaver.Tools;

/// <summary>A hand tool that cuts trees (axe, chainsaw). The HUD, timber card and felling guide read the active one.</summary>
public interface IChopTool
{
    /// <summary>Display name ("Axe", "Chainsaw").</summary>
    string ToolName { get; }
    /// <summary>What it would cut right now, if anything.</summary>
    ChopTarget? Target { get; }
    /// <summary>True while this tool is in your hands.</summary>
    bool Equipped { get; set; }
    /// <summary>Button prompt for the primary action ("" if none), e.g. "[LMB] Saw".</summary>
    string PromptText();
}
