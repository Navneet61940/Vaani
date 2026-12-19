using System.Reflection;
using VAANI.Shell.Theme;
using Xunit.Sdk;

// UiText.Language is process-wide static state. Several tests (and view-models they build) change it; left alone it leaks
// into the next test and makes language-dependent assertions order-dependent. Every test ends by putting it back to English.
[assembly: VAANI.Tests.ResetUiLanguage]

namespace VAANI.Tests;

[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class ResetUiLanguageAttribute : BeforeAfterTestAttribute
{
    // No Before(): xUnit runs it AFTER the test class constructor, which would undo a language a fixture set on purpose.
    public override void After(MethodInfo methodUnderTest) => UiText.Language = UiLanguage.English;
}
