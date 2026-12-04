namespace WonderBuild.Core.Llm.PromptCache;

public interface IPrefixHashTracker
{
    string? CommittedHash { get; }
    bool HasCommitted(string sessionHash);
    void CommitSessionPrefixHash(string sessionHash);
    void ResetSessionHash();
}