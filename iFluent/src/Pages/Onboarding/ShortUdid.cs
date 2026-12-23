namespace iFluent.Pages.Onboarding;

public static partial class OnboardingDialogs
{
    private static string ShortUdid(string udid) =>
        udid.Length <= 12 ? udid : $"{udid[..6]}...{udid[^4..]}";
}
