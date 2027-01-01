namespace Weir.Core.Jobs;

/// <summary>A workflow's folders cannot be used as they are. The message is a sentence for the person, naming the workflow and the folder.</summary>
public sealed class WorkflowFoldersException : Exception
{
    public WorkflowFoldersException()
    {
    }

    public WorkflowFoldersException(string message)
        : base(message)
    {
    }

    public WorkflowFoldersException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
