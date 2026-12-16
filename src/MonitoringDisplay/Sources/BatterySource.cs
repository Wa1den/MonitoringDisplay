namespace MonitoringDisplay.Sources;

/// <summary>Charge of a wireless device: percent and whether it is on the cable.</summary>
public sealed record Battery(int Percent, bool Charging);
