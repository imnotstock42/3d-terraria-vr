namespace Terraria3DVR;

// One button doing two jobs: a quick press, or keeping it down.
public sealed class TapHold
{
	public const int HoldTicks = 22; // sixtieths of a second

	private int _held;
	private bool _spent;

	public bool Tapped { get; private set; }
	public bool Held { get; private set; } // true once, the moment it counts as held

	public void Update(bool down)
	{
		Tapped = Held = false;
		if (down)
		{
			_held++;
			if (_held >= HoldTicks && !_spent)
				Held = _spent = true;
			return;
		}
		Tapped = _held > 0 && !_spent;
		_held = 0;
		_spent = false;
	}
}
