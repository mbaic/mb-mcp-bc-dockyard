function Get-BcDockyardContainerStatus {
    <#
    .SYNOPSIS
        State, server configuration and resource usage of one container.
    .DESCRIPTION
        Server configuration and resource fields are only filled when the container is running.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name
    )

    $container = Assert-BcDockyardContainer -Name $Name
    $label = @(Get-BcContainers -includeLabels | Where-Object { $_ -and "$($_.name)" -eq $container.Name }) | Select-Object -First 1

    $status = [ordered]@{
        name                  = $container.Name
        state                 = $container.State
        bcVersion             = "$($label.version)"
        country               = "$($label.country)"
        serverInstance        = $null
        authentication        = $null
        apiServicesEnabled    = $null
        odataServicesEnabled  = $null
        developerServicesPort = $null
        odataPort             = $null
        ssl                   = $null
        multitenant           = $null
        cpuPercent            = $null
        memoryUsage           = $null
        netIO                 = $null
        blockIO               = $null
    }

    if ($container.State -eq 'running') {
        $cfg = Get-BcContainerServerConfiguration -ContainerName $container.Name
        $status.serverInstance = "$($cfg.ServerInstance)"
        $status.authentication = "$($cfg.ClientServicesCredentialType)"
        $status.apiServicesEnabled = ConvertTo-BcDockyardBool $cfg.ApiServicesEnabled
        $status.odataServicesEnabled = ConvertTo-BcDockyardBool $cfg.ODataServicesEnabled
        $status.developerServicesPort = ConvertTo-BcDockyardInt $cfg.DeveloperServicesPort
        $status.odataPort = ConvertTo-BcDockyardInt $cfg.ODataServicesPort
        $status.ssl = ConvertTo-BcDockyardBool $cfg.ODataServicesSSLEnabled
        $status.multitenant = ConvertTo-BcDockyardBool $cfg.Multitenant

        $stats = Invoke-BcDockyardDocker -Arguments @('stats', '--no-stream', '--format', '{{.CPUPerc}};{{.MemUsage}};{{.NetIO}};{{.BlockIO}}', $container.Name)
        $line = $stats.Stdout | Where-Object { "$_".Trim() } | Select-Object -First 1
        if ($line) {
            $parts = "$line".Trim().Split(';')
            if ($parts.Count -ge 4) {
                $cpu = 0.0
                $cpuText = $parts[0].Trim().TrimEnd('%')
                if ([double]::TryParse($cpuText, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref] $cpu)) {
                    $status.cpuPercent = $cpu
                }
                $status.memoryUsage = $parts[1].Trim()
                $status.netIO = $parts[2].Trim()
                $status.blockIO = $parts[3].Trim()
            }
        }
    }
    [pscustomobject]$status
}
