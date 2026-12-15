using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Core_API;

// Generic helper that registers a full set of REST (CRUD) endpoints for any EF Core entity,
// so each entity doesn't need its own hand-written endpoints.
internal static class EntityEndpoints
{
    // Usage: app.MapEntityEndpoints<Member>("/members", "Member");
    // Registers GET (list), GET by id, POST, PUT and DELETE under the given path.
    // userType is only used for the User hierarchy (Member, Staff, ...), which share one table
    // and are told apart by the UserType column.
    public static void MapEntityEndpoints<TEntity>(this WebApplication app, string path, string? userType = null)
        where TEntity : class
    {
        // All routes below share the same URL prefix and are grouped under one tag in Swagger/OpenAPI.
        var group = app.MapGroup(path).WithTags(path.Trim('/'));

        // GET /path - list all records (read-only, so no change tracking needed).
        group.MapGet("/", async (WellnessCenterContext db) =>
        {
            IQueryable<TEntity> query = db.Set<TEntity>().AsNoTracking();
            if (userType is not null)
            {
                // Only return rows of this user subtype, since all users live in one table.
                query = query.Where(entity => EF.Property<string>(entity, nameof(User.UserType)) == userType);
            }

            return await query.ToListAsync();
        });

        // GET /path/{id} - fetch one record by primary key.
        group.MapGet("/{id:int}", async (int id, WellnessCenterContext db) =>
        {
            var entity = await db.Set<TEntity>().FindAsync(id);
            // The GetType check stops e.g. /members/5 from returning a Staff row: FindAsync matches by
            // key across the whole User table, so the exact runtime type must be verified.
            return entity is not null && entity.GetType() == typeof(TEntity)
                ? Results.Ok(entity)
                : Results.NotFound();
        });

        // POST /path - create a record from the JSON body.
        group.MapPost("/", async (TEntity input, WellnessCenterContext db) =>
        {
            // Use EF Core's model metadata to find the primary key, since TEntity is generic.
            var entityType = db.Model.FindEntityType(typeof(TEntity))!;
            var key = entityType.FindPrimaryKey()!.Properties.Single();
            // New records must have ID 0 so the database generates the real ID.
            if ((int)key.PropertyInfo!.GetValue(input)! != 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [key.Name] = ["The ID must be zero when creating a record."]
                });
            }

            // Force the discriminator to match the endpoint so clients can't create a Member via /staff, etc.
            if (input is User user)
            {
                user.UserType = userType;
            }

            var errors = Validate(input, entityType);
            if (errors.Count != 0)
            {
                return Results.ValidationProblem(errors);
            }

            db.Set<TEntity>().Add(input);
            await db.SaveChangesAsync();
            var id = key.PropertyInfo.GetValue(input);
            return Results.Created($"{path}/{id}", input);
        });

        // PUT /path/{id} - overwrite an existing record with the JSON body.
        group.MapPut("/{id:int}", async (int id, TEntity input, WellnessCenterContext db) =>
        {
            var entity = await db.Set<TEntity>().FindAsync(id);
            if (entity is null || entity.GetType() != typeof(TEntity))
            {
                return Results.NotFound();
            }

            var entityType = db.Model.FindEntityType(typeof(TEntity))!;
            var key = entityType.FindPrimaryKey()!.Properties.Single();
            // Body ID may be omitted (0) but must not contradict the URL.
            var inputId = (int)key.PropertyInfo!.GetValue(input)!;
            if (inputId != 0 && inputId != id)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [key.Name] = ["The body ID must be zero or match the route ID."]
                });
            }

            if (input is User user)
            {
                user.UserType = userType;
            }

            var errors = Validate(input, entityType);
            if (errors.Count != 0)
            {
                return Results.ValidationProblem(errors);
            }

            // Copy every non-key column from the request body onto the tracked entity so EF Core
            // generates an UPDATE for only what changed. UserType is skipped to keep the discriminator intact.
            var entry = db.Entry(entity);
            foreach (var property in entityType.GetProperties())
            {
                if (!property.IsPrimaryKey() && !(input is User && property.Name == nameof(User.UserType)))
                {
                    entry.Property(property.Name).CurrentValue = property.PropertyInfo!.GetValue(input);
                }
            }

            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // DELETE /path/{id} - remove a record.
        group.MapDelete("/{id:int}", async (int id, WellnessCenterContext db) =>
        {
            var entity = await db.Set<TEntity>().FindAsync(id);
            if (entity is null || entity.GetType() != typeof(TEntity))
            {
                return Results.NotFound();
            }

            db.Set<TEntity>().Remove(entity);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    // Manual validation (minimal APIs don't run DataAnnotations automatically).
    // Returns a map of property name -> error messages, in the shape Results.ValidationProblem expects.
    private static Dictionary<string, string[]> Validate<TEntity>(TEntity input, IEntityType entityType)
        where TEntity : class
    {
        // 1. Run DataAnnotations attributes ([Required], [StringLength], ...) on the model.
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true);

        // 2. Add checks based on the EF Core model: non-nullable columns must have a value,
        //    and enum values must be defined (JSON could otherwise send e.g. 999).
        foreach (var property in entityType.GetProperties())
        {
            var value = property.PropertyInfo?.GetValue(input);
            if (!property.IsNullable && value is null)
            {
                results.Add(new ValidationResult($"{property.Name} is required.", [property.Name]));
            }
            else if (value is not null && value.GetType().IsEnum && !Enum.IsDefined(value.GetType(), value))
            {
                results.Add(new ValidationResult($"{property.Name} is not a valid value.", [property.Name]));
            }
        }

        // Flatten to (property, message) pairs, then group messages by property name.
        return results
            .SelectMany(result => result.MemberNames.DefaultIfEmpty(string.Empty),
                (result, name) => (name, message: result.ErrorMessage ?? "Invalid value."))
            .GroupBy(error => error.name)
            .ToDictionary(group => group.Key, group => group.Select(error => error.message).Distinct().ToArray());
    }
}
