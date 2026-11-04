# Tests de contrato

Suites abstractas por puerto (`IBlobStore`, `IReplicationTarget`, `IImportSource`, `IIdentityProvider`, ver ADR-0017). Cada adaptador hereda de la suite y la pasa.

Este directorio está vacío a propósito en la Fase 0: las suites nacen con el puerto correspondiente (spike S1 para `IBlobStore`) y se convertirán en proyecto xUnit entonces.
