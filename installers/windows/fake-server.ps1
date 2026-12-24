# Stand-in for the server, on loopback: link and refresh of tokens only. Codes starting with GOOD are accepted.
param([Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Requests)

$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
$rotation = 0
while ($true) {
    $context = $listener.GetContext()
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

    $bytes = [System.Text.Encoding]::UTF8.GetBytes($reply)
    $context.Response.StatusCode = $status
    $context.Response.ContentType = 'application/json'
    $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $context.Response.Close()
}
