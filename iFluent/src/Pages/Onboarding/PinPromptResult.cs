namespace iFluent.Pages.Onboarding;

public readonly record struct PinPromptResult(bool Saved, string? Pin, bool NoPin);
