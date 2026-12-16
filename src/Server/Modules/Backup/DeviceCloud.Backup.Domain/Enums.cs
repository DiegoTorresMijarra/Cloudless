namespace DeviceCloud.Backup.Domain;

public enum ScheduleKind { Interval, Cron }

public enum DeleteMode { Keep, Propagate }

public enum RunState { Planning, Uploading, Completed, CompletedWithErrors, Failed, Cancelled, Abandoned }

public enum PlanPhase { Open, Closing, Linking, Done }

public enum RunTrigger { Scheduled, Manual }

public enum MassDeletionDecision { None, Applied, Pending }
