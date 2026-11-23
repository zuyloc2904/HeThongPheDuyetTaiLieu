SELECT * FROM Documents;

SELECT Id, Title, CreatedBy, Approver, Status, CreatedAt
FROM Documents
ORDER BY CreatedAt DESC;

SELECT Id, Title, Content, Approver, Status, UpdatedAt
FROM Documents;

SELECT *
FROM Documents
ORDER BY CreatedAt DESC;