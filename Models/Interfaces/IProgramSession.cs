namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IProgramSession
    {
        int SessionId { get; set; }
        int ServiceId { get; set; }
        int InstructorId { get; set; }
        string RoomLocation { get; set; }
        DateTime StartTime { get; set; }
        DateTime EndTime { get; set; }
        int MaxCapacity { get; set; }
        int ReservedCount { get; set; }

        void CreateSession();
        void UpdateSchedule(DateTime startTime, DateTime endTime, string roomLocation);
        bool CheckCapacity();
        void GetRoster();
    }
}
