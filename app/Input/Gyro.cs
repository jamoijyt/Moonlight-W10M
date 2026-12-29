using System;
using Moonlight.Core;
using MoonlightNative;
using Windows.Devices.Sensors;
using Windows.Graphics.Display;

namespace Moonlight.Input
{
    // Aim by turning the phone. Goes to the right stick or the mouse.
    public sealed class Gyro
    {
        private readonly Gyrometer sensor = Gyrometer.GetDefault();
        private DateTimeOffset last;
        private double restX, restY;
        private bool running;

        public static bool IsAvailable { get { return Gyrometer.GetDefault() != null; } }

        public Func<bool> ShouldAim = () => true;       // asked on the sensor's thread, so keep it simple

        public void Start()
        {
            if (sensor == null || running) return;
            running = true;
            last = default(DateTimeOffset);
            restX = restY = 0;
            sensor.ReadingTransform = DisplayInformation.GetForCurrentView().CurrentOrientation;
            sensor.ReportInterval = Math.Max(sensor.MinimumReportInterval, 8);
            sensor.ReadingChanged += OnReading;
        }

        public void Turn(DisplayOrientations orientation) { if (running) sensor.ReadingTransform = orientation; }

        public void Stop()
        {
            if (!running) return;
            running = false;
            sensor.ReadingChanged -= OnReading;
            sensor.ReportInterval = 0;
            Mixer.SetGyro(0, 0);
        }

        private void OnReading(Gyrometer s, GyrometerReadingChangedEventArgs e)
        {
            var reading = e.Reading;
            double seconds = last == default(DateTimeOffset) ? 0 : (reading.Timestamp - last).TotalSeconds;
            last = reading.Timestamp;
            if (!running) return;
            if (!ShouldAim()) { Mixer.SetGyro(0, 0); return; }

            // Degrees per second. The sensor counts turning left as positive, so that one is flipped: right and up are positive here.
            double turn = -reading.AngularVelocityY, tip = reading.AngularVelocityX, speed = Settings.GyroSpeed;
            double steady = Math.Sqrt(turn * turn + tip * tip);
            if (steady < 1.2) { turn = tip = 0; }           // hand tremor and sensor drift

            if (Settings.GyroTarget == GyroTarget.Mouse)
            {
                if (seconds <= 0 || seconds > 0.1) return;
                restX += turn * seconds * 14 * speed;
                restY -= tip * seconds * 14 * speed;
                int x = (int)restX, y = (int)restY;
                restX -= x; restY -= y;
                if (x != 0 || y != 0) StreamEngine.MouseMove(x, y);
            }
            else
            {
                double rx = turn / 110 * speed, ry = tip / 110 * speed, size = Math.Sqrt(rx * rx + ry * ry);
                if (size > 0)
                {
                    // Games ignore the first part of a stick's travel. Start just past it, so small movements count.
                    double lifted = Math.Min(1, 0.2 + size * 0.8);
                    rx *= lifted / size; ry *= lifted / size;
                }
                Mixer.SetGyro(rx, ry);
            }
        }
    }
}
