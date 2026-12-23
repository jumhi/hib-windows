namespace HIB.FakePhone;

/// <summary>Tests that must not run beside a window test: those set <c>HibFeatures.UiDispatcher</c>, which is one for the whole program.</summary>
[CollectionDefinition(nameof(Alone), DisableParallelization = true)]
public class Alone;
