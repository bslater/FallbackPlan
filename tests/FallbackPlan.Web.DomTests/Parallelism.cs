// Test classes run concurrently, one worker per core, and the tests inside a
// class run in order. Every test starts its own console host (DomHarness:
// its own state directory, port and fake service) and opens its own browser
// context, so the only thing a class shares with another is the one Chromium,
// which serves contexts side by side. A class that must run alone says which
// part of the process it shares, beside its [DoNotParallelize].
[assembly: Parallelize(Workers = 0, Scope = ExecutionScope.ClassLevel)]
