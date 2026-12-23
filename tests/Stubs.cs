// Stand-in for BuzzGUI.Interfaces' Sample, so the engine builds without ReBuzz.
namespace Buzz.MachineInterface
{
    public struct Sample
    {
        public float L;
        public float R;
        public Sample(float l, float r) { L = l; R = r; }
    }
}
