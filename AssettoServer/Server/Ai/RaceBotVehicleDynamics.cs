using System;
using AssettoServer.Server.Configuration.Extra;

namespace AssettoServer.Server.Ai;

public readonly record struct RaceBotVehicleStep(float SpeedMetersPerSecond, float AccelerationMetersPerSecondSquared);
public readonly record struct RaceBotVehicleTelemetry(byte ProtocolGear, ushort EngineRpm);

public static class RaceBotVehicleDynamics
{
    private const float HundredKphMs = 100 / 3.6f;
    private const float DrivetrainEfficiency = 0.82f;

    public static RaceBotVehicleStep Step(float currentSpeed, float targetSpeed, float deltaSeconds,
        RaceBotVehicleProfile profile)
    {
        currentSpeed = Math.Max(0, currentSpeed);
        targetSpeed = Math.Clamp(targetSpeed, 0, profile.TopSpeedMs);
        deltaSeconds = Math.Max(0, deltaSeconds);
        if (deltaSeconds == 0 || Math.Abs(targetSpeed - currentSpeed) < 0.001f)
            return new RaceBotVehicleStep(targetSpeed, 0);

        float acceleration;
        if (targetSpeed < currentSpeed)
        {
            acceleration = -profile.MaxBrakeDeceleration;
        }
        else
        {
            float referenceAcceleration = HundredKphMs / profile.ZeroToHundredSeconds;
            float wheelPowerWatts = profile.PowerKw * 1000 * DrivetrainEfficiency;
            float powerLimitedAcceleration = wheelPowerWatts
                                             / (profile.MassKg * Math.Max(4, currentSpeed));

            float topSpeed = Math.Max(1, profile.TopSpeedMs);
            float dragAcceleration = wheelPowerWatts * currentSpeed * currentSpeed
                                     / (profile.MassKg * topSpeed * topSpeed * topSpeed);
            float physicalAcceleration = Math.Max(0, powerLimitedAcceleration - dragAcceleration);
            float physicalBlend = Math.Clamp((currentSpeed - HundredKphMs) / 10, 0, 1);
            acceleration = referenceAcceleration
                           + (physicalAcceleration - referenceAcceleration) * physicalBlend;
        }

        float nextSpeed = Math.Max(0, currentSpeed + acceleration * deltaSeconds);
        if ((acceleration < 0 && nextSpeed < targetSpeed) || (acceleration > 0 && nextSpeed > targetSpeed))
        {
            nextSpeed = targetSpeed;
            acceleration = 0;
        }

        return new RaceBotVehicleStep(nextSpeed, acceleration);
    }

    internal static ushort GetLaunchRpm(RaceBotVehicleProfile profile, long elapsedMilliseconds, int driverSeed)
    {
        static float SmoothStep(float value)
        {
            float t = Math.Clamp(value, 0, 1);
            return t * t * (3 - 2 * t);
        }

        // Use the driver's existing seed without consuming randomness from the driving model.
        int range = (profile.UpshiftRpm ?? profile.EngineMaxRpm) - profile.EngineIdleRpm;
        float rise = range * (0.54f + (driverSeed & 255) * (0.04f / 255));
        float seconds = elapsedMilliseconds / 1000f;
        // Build revs from three seconds to one second before green, then hold through lights out.
        float throttle = SmoothStep((seconds + 3) / 2);
        float clutchLoad = SmoothStep(seconds - 0.25f);
        // A blocked car must return to idle even if road speed never catches up.
        float timeout = Math.Clamp(profile.ZeroToHundredSeconds, 2, 5);
        float release = SmoothStep(seconds - timeout);
        float rpm = profile.EngineIdleRpm + rise * throttle * (1 - 0.15f * clutchLoad) * (1 - release);
        return (ushort)MathF.Round(rpm);
    }

    public static RaceBotVehicleTelemetry GetTelemetry(float speedMetersPerSecond, RaceBotVehicleProfile profile,
        byte previousProtocolGear = 1)
    {
        if (profile.GearRpmPerKph is { Length: > 0 } ratios)
        {
            float kph = Math.Max(0, speedMetersPerSecond) * 3.6f;
            int shift = profile.UpshiftRpm ?? profile.EngineMaxRpm;
            // Protocol gear 2 is first. Leave a small margin on downshifts to avoid hunting.
            int index = Math.Clamp(previousProtocolGear - 2, 0, ratios.Length - 1);
            while (index > 0 && kph * ratios[index - 1] < shift * 0.95f)
                index--;
            while (index + 1 < ratios.Length && kph * ratios[index] >= shift)
                index++;
            float engineRpm = Math.Clamp(kph * ratios[index], profile.EngineIdleRpm, profile.EngineMaxRpm);
            return new RaceBotVehicleTelemetry((byte)(index + 2), (ushort)MathF.Round(engineRpm));
        }

        float normalizedSpeed = Math.Clamp(speedMetersPerSecond / Math.Max(1, profile.TopSpeedMs), 0, 1);
        int gear = normalizedSpeed <= 0.001f
            ? 1
            : Math.Clamp((int)MathF.Ceiling(normalizedSpeed * profile.GearCount), 1, profile.GearCount);
        float gearStart = (gear - 1f) / profile.GearCount;
        float gearProgress = Math.Clamp((normalizedSpeed - gearStart) * profile.GearCount, 0, 1);
        float rpmFraction = normalizedSpeed <= 0.001f ? 0 : 0.52f + gearProgress * 0.48f;
        int rpm = (int)MathF.Round(profile.EngineIdleRpm
                                  + (profile.EngineMaxRpm - profile.EngineIdleRpm) * rpmFraction);

        // AC encodes reverse as 0, neutral as 1, first as 2, and so on.
        return new RaceBotVehicleTelemetry((byte)(gear + 1), (ushort)Math.Clamp(rpm, 0, ushort.MaxValue));
    }
}
