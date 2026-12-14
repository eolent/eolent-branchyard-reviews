using System;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Errors;

namespace Branchyard.Reviews.Application;

/// <summary>The stable error codes of the module's operations (spec/error-format.md section 3), declared with their status under <c>errors</c> in <c>module.json</c>.</summary>
public static class ReviewErrors
{
    /// <summary>T1: <c>sources</c> does not know the project (422).</summary>
    public const string ProjectNotFound = "Reviews.Targets.ProjectNotFound";

    /// <summary>T1: the project is a target already (409).</summary>
    public const string AlreadyATarget = "Reviews.Targets.AlreadyATarget";

    /// <summary>R7: the run is not waiting, queued or running, or it is being stopped already (409).</summary>
    public const string NotInProgress = "Reviews.Runs.NotInProgress";

    /// <summary>R3 rule 1: the target is disabled, its project deactivated, or the project is no target (409).</summary>
    public const string TargetDisabled = "Reviews.Runs.TargetDisabled";

    /// <summary>R3 rule 2: the pull request is not open (409).</summary>
    public const string PullRequestClosed = "Reviews.Runs.PullRequestClosed";

    /// <summary>R3 rule 6: a run of the same head is in progress (409).</summary>
    public const string RunInProgress = "Reviews.Runs.RunInProgress";

    /// <summary>A start rule of another add-on refused the run (409); the parameter <c>rule</c> holds its code.</summary>
    public const string RefusedByRule = "Reviews.Runs.RefusedByRule";

    /// <summary>X7: a worker reported a failure code it may not report (422).</summary>
    public const string UnknownFailure = "Reviews.Worker.UnknownFailure";

    /// <summary>The error a person gets for a manual run that a start rule refused (R2, R3).</summary>
    public static EolentException Refused(string ruleCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleCode);
        return ruleCode switch
        {
            ReasonCodes.TargetDisabled => EolentException.Of(TargetDisabled, 409),
            ReasonCodes.PullRequestClosed or ReasonCodes.HeadNotCurrent => EolentException.Of(PullRequestClosed, 409),
            ReasonCodes.RunInProgress or ReasonCodes.SameHead => EolentException.Of(RunInProgress, 409),
            _ => EolentException.Of(RefusedByRule, 409, ("rule", ruleCode)),
        };
    }
}
