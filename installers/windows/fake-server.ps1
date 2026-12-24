# Stand-in for the server, on loopback: link, refresh of tokens and an empty list of Jobs. Codes starting with GOOD are accepted.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Requests)

$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
$rotation = 0
while ($true) {
    # In short waits: a blocked call would make stopping this job take minutes.
    $next = $listener.GetContextAsync()
    while (-not $next.Wait(200)) { }
    $context = $next.Result
    $request = $context.Request
    $body = [System.IO.StreamReader]::new($request.InputStream).ReadToEnd()
    $form = @{}
    foreach ($pair in $body.Split('&', [StringSplitOptions]::RemoveEmptyEntries)) {
        $name, $value = $pair.Split('=', 2)
        $form[$name] = [Uri]::UnescapeDataString(($value -replace '\+', ' '))
    }

    $status = 503
    $reply = '{}'
    if ($request.Url.AbsolutePath -eq '/connect/token') {
        $linking = $form.ContainsKey('link_code')
        if ($linking) {
            Add-Content -Path $Requests -Value $form['link_code']
            # Long enough for the test to see the command line of the process that is linking.
            Start-Sleep -Seconds 3
        }
        if ($linking -and -not $form['link_code'].StartsWith('GOOD')) {
            $status = 400
            $reply = '{"error":"invalid_grant"}'
        }
        else {
            $rotation++
            $status = 200
            $reply = @{ access_token = "access-$rotation"; refresh_token = "refresh-$rotation"; token_type = 'Bearer'
                expires_in = 3600; device_id = '11111111-2222-3333-4444-555555555555' } | ConvertTo-Json
        }
    }

    # "unlink" is refused while the test leaves this file.
    if ($request.Url.AbsolutePath -eq '/api/devices/me/unlink' -and -not (Test-Path "$Requests.refuse-unlink")) {
        Add-Content -Path "$Requests.unlinked" -Value $request.Url.Query
        $context.Response.StatusCode = 204
        $context.Response.Close()
        continue
    }

    # Without this answer "link" would retry for minutes before ending.
    # The probe the client makes before using an address.
    if ($request.Url.AbsolutePath -eq '/.well-known/openid-configuration') {
        $status = 200
    }
    if ($request.Url.AbsolutePath.EndsWith('/device/jobs')) {
        $status = 200
        $reply = @{ deviceId = '11111111-2222-3333-4444-555555555555'; serverTime = [DateTimeOffset]::UtcNow.ToString('o'); jobs = @() } |
            ConvertTo-Json
    }

    $bytes = [System.Text.Encoding]::UTF8.GetBytes($reply)
    $context.Response.StatusCode = $status
    $context.Response.ContentType = 'application/json'
    $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $context.Response.Close()
}
