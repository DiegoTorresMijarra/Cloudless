namespace DeviceCloud.Identity.Domain;

public enum GlobalRole { User = 0, Admin = 1, Superadmin = 2 }

public enum UserStatus { PendingActivation = 0, Active = 1, Deactivated = 2 }

/// <summary>Kind of credential. Only <see cref="Password"/> today; extensible for TOTP and passkeys.</summary>
public enum CredentialKind { Password = 0 }

public enum InvitationPurpose { Activation = 0, PasswordReset = 1 }

public enum DevicePlatform { Android = 0, Windows = 1, Linux = 2 }

public enum DeviceStatus { Active = 0, RelinkRequired = 1, Revoked = 2 }

public enum TokenKind { ApiKey = 0, Ai = 1 }

public enum OAuthClientKind { FirstPartyPwa = 0, FirstPartyAgent = 1, ThirdParty = 2 }
