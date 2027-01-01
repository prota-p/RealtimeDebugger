namespace LoadSample;

/// <summary>The area the actors move in.</summary>
internal sealed record Field(double Width, double Height);

/// <summary>One moving thing. Every frame it steps, bounces off the walls, and fires at a fixed interval.</summary>
internal sealed class Actor(int id, Field field)
{
    private const double Speed = 0.35;

    private const int FireEveryFrames = 20;

    private double _x = 3 + (id * 7);
    private double _y = 2 + (id * 5);
    private double _directionX = 1;
    private double _directionY = id % 2 == 0 ? 1 : -1;
    private int _shotCount;

    public void Update(long frame)
    {
        Step();
        Bounce();
        if ((frame + id) % FireEveryFrames == 0)
        {
            Fire(frame);
        }
    }

    private void Step()
    {
        var stepX = _directionX * Speed;
        var stepY = _directionY * Speed;
        _x += stepX;
        _y += stepY;
    }

    private void Bounce()
    {
        if (_x < 0 || _x > field.Width)
        {
            _directionX = -_directionX;
        }

        if (_y < 0 || _y > field.Height)
        {
            _directionY = -_directionY;
        }
    }

    private void Fire(long frame)
    {
        _shotCount++;
        var shot = new Shot(id, _shotCount, frame, _x, _y);
        shot.Describe();
    }
}

/// <summary>What an actor fired.</summary>
internal sealed record Shot(int ActorId, int Number, long Frame, double X, double Y)
{
    public string Describe()
    {
        var text = $"actor {ActorId} shot {Number} at ({X:F1}, {Y:F1})";
        return text;
    }
}
