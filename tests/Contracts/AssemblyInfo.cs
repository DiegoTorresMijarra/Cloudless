// The memory-bound assertion of the large Blob test measures the process heap: no other test may run at the same time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
