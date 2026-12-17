using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class ProgramSession : IProgramSession
    {
        [Key]
        public int SessionId { get; set; }

        [Range(1, int.MaxValue)]
        public int ServiceId { get; set; }

        [Range(1, int.MaxValue)]
        public int InstructorId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string RoomLocation { get; set; } = string.Empty;

        [Required]
        public DateTime StartTime { get; set; }

        [Required]
        public DateTime EndTime { get; set; }

        [Range(1, 1000)]
        public int MaxCapacity { get; set; }

        // Stored count used for capacity checks; the registration page increments it when it creates a reservation.
        [Range(0, 1000)]
        public int ReservedCount { get; set; }

        // A cancelled session is kept for the record but hidden from every normal query (see the filter in the context).
        public bool IsCancelled { get; set; }

        [StringLength(300)]
        public string? CancellationReason { get; set; }

        // UTC, like every other stored time.
        public DateTime? CancelledAt { get; set; }

        // In-memory only: a private field, so EF does not persist it.
        Dictionary<int, User> Roster = new Dictionary<int, User>();

        //Constructor to initialize a new program session with required properties.
        public void CreateSession(DateTime startTime, DateTime endTime, string roomLocation, int maxCapacity)
        {
            StartTime = startTime;
            EndTime = endTime;
            RoomLocation = roomLocation;
            MaxCapacity = maxCapacity;
            ReservedCount = 0; // Initialize reserved count to zero when scheduling a new session
            Roster = new Dictionary<int, User>();
        }

        public void UpdateSchedule(DateTime startTime, DateTime endTime, string roomLocation)
        {
            StartTime = startTime;
            EndTime = endTime;
            RoomLocation = roomLocation;
        }

        public bool CheckCapacity() => ReservedCount < MaxCapacity;

        //Method to add a user to the session roster if capacity allows.
        public void AddToRoster(User user)
        {
            int id = user.UserId;

            if (id < 0) throw new ArgumentOutOfRangeException("userId", "User ID must be positive.");

            if (!CheckCapacity()) throw new ArgumentException("Cannot be added to Roster; Roster is full");

            else 
            {
                Roster.Add(id, user);
                ReservedCount++;
            }

        }

        //Method to remove a user from the session roster.
        public void RemoveFromRoster(User user)
        {
            int id = user.UserId;

            if (id < 0) throw new ArgumentOutOfRangeException("userId", "User ID must be positive.");
            if (!Roster.ContainsKey(id)) throw new ArgumentException("User ID not found in Roster");
            else
            {
                Roster.Remove(id);
                ReservedCount--;
            }
        }
        public Dictionary<int, User> GetRoster() => Roster;

        
    }
}
