namespace Raconteur.Models;

/// <summary>Thrown by feed services. The message is always safe to show to the user.</summary>
public class FeedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Thrown by comment services. The message is always safe to show to the user.</summary>
public class CommentException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Thrown when speech cannot start. The message is always safe to show to the user.</summary>
public class NarratorException(string message, Exception? inner = null) : Exception(message, inner);
