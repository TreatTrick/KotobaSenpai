// WPF Baml2006SchemaContext is not thread-safe across concurrent STA threads during first BAML load.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
