namespace TaskTrackerAPI.Services;

public static class ProjectPermissionKeys
{
    public const string ProjectsRead = "Projects.Read";
    public const string TasksRead = "Tasks.Read";
    public const string CommentsRead = "Comments.Read";
    public const string CommentsCreate = "Comments.Create";
    public const string CommentsUpdateOwn = "Comments.UpdateOwn";
    public const string CommentsDeleteOwn = "Comments.DeleteOwn";
    public const string MembersRead = "Members.Read";
    public const string ReportsRead = "Reports.Read";
    public const string AuditRead = "Audit.Read";
    public const string ProjectsUpdate = "Projects.Update";
    public const string ProjectsArchive = "Projects.Archive";
    public const string ProjectsRestore = "Projects.Restore";
    public const string ProjectsTransferOwnership = "Projects.TransferOwnership";
    public const string MembersManage = "Members.Manage";
    public const string MembersAssignRole = "Members.AssignRole";
    public const string TasksCreate = "Tasks.Create";
    public const string TasksEdit = "Tasks.Edit";
    public const string TasksAssign = "Tasks.Assign";
    public const string TasksChangeStatus = "Tasks.ChangeStatus";
    public const string TasksCancel = "Tasks.Cancel";
    public const string TasksReopenCancelled = "Tasks.ReopenCancelled";
    public const string TasksDelete = "Tasks.Delete";

    // These capabilities remain exclusive to the project owner. Keeping this list
    // centralized prevents a custom member role from bypassing the business rules.
    public static readonly IReadOnlySet<string> OwnerOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        AuditRead, ProjectsUpdate, ProjectsArchive, ProjectsRestore, ProjectsTransferOwnership,
        MembersManage, MembersAssignRole, TasksCreate, TasksEdit, TasksAssign,
        TasksChangeStatus, TasksCancel, TasksReopenCancelled, TasksDelete
    };

    public static bool IsOwnerOnly(string key) => OwnerOnly.Contains(key);

    public static readonly IReadOnlyDictionary<string, string> Catalog = new Dictionary<string, string>
    {
        [ProjectsRead] = "View the project and its members.",
        [TasksRead] = "View tasks in the project.",
        [CommentsRead] = "View task comments in the project.",
        [CommentsCreate] = "Add comments to project tasks.",
        [CommentsUpdateOwn] = "Edit comments created by the current user.",
        [CommentsDeleteOwn] = "Delete comments created by the current user.",
        [MembersRead] = "View the project member list.",
        [ReportsRead] = "View project reports.",
        [AuditRead] = "View project activity history.",
        [ProjectsUpdate] = "Update project details.",
        [ProjectsArchive] = "Archive the project.",
        [ProjectsRestore] = "Restore the project.",
        [ProjectsTransferOwnership] = "Transfer project ownership.",
        [MembersManage] = "Add and remove project members.",
        [MembersAssignRole] = "Assign approved project roles to members.",
        [TasksCreate] = "Create tasks in the project.",
        [TasksEdit] = "Edit task details.",
        [TasksAssign] = "Assign tasks to project members.",
        [TasksChangeStatus] = "Advance a task through its normal workflow.",
        [TasksCancel] = "Cancel an open task.",
        [TasksReopenCancelled] = "Reopen a cancelled task as ToDo.",
        [TasksDelete] = "Delete a task that has no comments."
    };
}
