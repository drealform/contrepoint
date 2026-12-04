using Xunit;

// The Presentation container shares process-wide singletons (UserSettingsManager.Instance and its SettingsChanged
// event). A settings save in one test would reach the view models of every test running at the same time and
// reload their state mid-test, so these tests run one at a time. The whole suite takes about a second.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
