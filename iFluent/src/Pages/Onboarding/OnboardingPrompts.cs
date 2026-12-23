using iFluent.Services;
namespace iFluent.Pages.Onboarding;

// Prompts the onboarding workflow needs from the UI layer (all shown as ContentDialogs over the window).
public sealed record OnboardingPrompts(
    Func<string, Task<bool>, CancellationToken, Task<bool>> ConfirmResetAsync,
    Func<string, string, CancellationToken, Task<(string? Pin, bool NoPin)>> PromptPinAsync,
    Func<TailscaleStatusSnapshot, CancellationToken, Task<TailscaleSetupResult>> PromptTailscaleAsync,
    Func<string, string, CancellationToken, Task<bool>> PromptActionRetryAsync);

public readonly record struct TailscaleSetupResult(
    bool Saved,
    bool Enabled,
    bool PreferOverLan,
    string? SelectedIp);
