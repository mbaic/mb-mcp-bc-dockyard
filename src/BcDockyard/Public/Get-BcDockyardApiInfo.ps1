function Get-BcDockyardApiInfo {
    <#
    .SYNOPSIS
        Data behind the reference script's API access guide: how to reach the container's APIs.
    .DESCRIPTION
        Read-only. No live API test, no credentials, no enabling of API services.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default'
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name
    $cfg = Get-BcContainerServerConfiguration -ContainerName $n

    $instance = "$($cfg.ServerInstance)"
    $apiOn = ConvertTo-BcDockyardBool $cfg.ApiServicesEnabled
    $odataOn = ConvertTo-BcDockyardBool $cfg.ODataServicesEnabled
    $ssl = ConvertTo-BcDockyardBool $cfg.ODataServicesSSLEnabled
    $port = ConvertTo-BcDockyardInt $cfg.ODataServicesPort
    if ($null -eq $port) { $port = 7048 }
    $auth = "$($cfg.ClientServicesCredentialType)"
    $multi = ConvertTo-BcDockyardBool $cfg.Multitenant
    if ($ssl) { $protocol = 'https' } else { $protocol = 'http' }

    # The container name only resolves on the Docker host (BcContainerHelper adds a hosts entry).
    $hostName = $n
    $containerIp = $null
    $resolves = Test-BcDockyardHostResolves -HostName $n
    if (-not $resolves) {
        $ip = Get-BcContainerIpAddress -containerName $n
        if ($ip) { $containerIp = "$ip"; $hostName = "$ip" }
    }

    # Published port = reachable from other machines through the docker host's name.
    $publishedPort = $null
    $portResult = Invoke-BcDockyardDocker -Arguments @('port', $n)
    $mapping = $portResult.Stdout | Where-Object { "$_" -like "$port/tcp*" } | Select-Object -First 1
    if ($mapping) {
        $publishedPort = ConvertTo-BcDockyardInt ("$mapping".Split(':')[-1].Trim())
    }

    $root = '{0}://{1}:{2}/{3}' -f $protocol, $hostName, $port, $instance
    $apiBase = "$root/api/v2.0"
    $tenantQuery = "?tenant=$Tenant"

    $notes = New-Object System.Collections.Generic.List[string]
    if (-not $apiOn) { $notes.Add('API services are disabled in this container (API calls return HTTP 405). Enabling them is not offered by this server.') }
    if (-not $odataOn) { $notes.Add('OData services are disabled in this container.') }
    if (-not $resolves) { $notes.Add("The name '$n' does not resolve on this machine; the container IP is used in the endpoints.") }
    if ($multi) { $notes.Add("Multitenant container: '?tenant=$Tenant' is required on every call.") }
    if ($ssl) { $notes.Add('The container uses SSL with a self-signed certificate: use -SkipCertificateCheck (PowerShell 7) or curl -k.') }
    if ($null -eq $publishedPort) { $notes.Add("Port $port is not published, so the API is not reachable from other machines.") }
    switch ($auth) {
        'Windows' { $notes.Add('Authentication is Windows, so use your Windows login (NTLM).') }
        # No 'Name: value' wording: the server's redactor masks the word after 'NavUserPassword:'.
        'NavUserPassword' { $notes.Add('Authentication is NavUserPassword, so use Basic authentication with a BC user name and password (never pass them through this server).') }
        'UserName' { $notes.Add('Authentication is UserName, so use Basic authentication with a BC user name and password (never pass them through this server).') }
        default { $notes.Add("Authentication is '$auth': requests need an OAuth bearer token.") }
    }

    [pscustomobject]@{
        serverInstance       = $instance
        apiServicesEnabled   = $apiOn
        odataServicesEnabled = $odataOn
        authentication       = $auth
        protocol             = $protocol
        port                 = $port
        hostName             = $hostName
        hostResolves         = $resolves
        containerIp          = $containerIp
        multitenant          = $multi
        publishedPort        = $publishedPort
        endpoints            = [pscustomobject]@{
            metadata          = '{0}/$metadata{1}' -f $apiBase, $tenantQuery
            customApiTemplate = '{0}/api/<publisher>/<group>/<version>/companies(<companyId>)/<entitySet>{1}' -f $root, $tenantQuery
            odataV4           = "{0}/ODataV4/Company('<company name>')/<publishedServiceName>{1}" -f $root, $tenantQuery
        }
        notes                = $notes.ToArray()
    }
}
