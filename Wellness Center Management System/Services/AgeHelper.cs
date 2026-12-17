namespace Wellness_Center_Management_System.Services
{
    public static class AgeHelper
    {
        // Accounts created before date of birth was collected default to DateTime.MinValue.
        public static bool HasDateOfBirth(DateTime dateOfBirth) => dateOfBirth.Year > 1900;

        public static int CalculateAge(DateTime dateOfBirth)
        {
            var today = DateTime.Today;
            var age = today.Year - dateOfBirth.Year;

            if (dateOfBirth.Date > today.AddYears(-age))
            {
                age--;
            }

            return age;
        }
    }
}
