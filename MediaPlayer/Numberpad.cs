namespace AVCoders.MediaPlayer;

public static class Numberpad
{
    private static readonly Dictionary<char, RemoteButton> Buttons = new()
    {
        { '0', RemoteButton.Button0 },
        { '1', RemoteButton.Button1 },
        { '2', RemoteButton.Button2 },
        { '3', RemoteButton.Button3 },
        { '4', RemoteButton.Button4 },
        { '5', RemoteButton.Button5 },
        { '6', RemoteButton.Button6 },
        { '7', RemoteButton.Button7 },
        { '8', RemoteButton.Button8 },
        { '9', RemoteButton.Button9 },
    };

    public static IEnumerable<RemoteButton> Digits(int number) => number.ToString().Select(digit => Buttons[digit]);

    public static async Task Press(int number, Action<RemoteButton> press, TimeSpan spacing, TimeProvider timeProvider)
    {
        foreach (var button in Digits(number))
        {
            press(button);
            await Task.Delay(spacing, timeProvider);
        }
    }
}
